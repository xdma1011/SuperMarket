using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Application.Common.Costing;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.Identity;
using SupermarketSystem.Domain.Common;
using SupermarketSystem.Domain.Inventory;
using SupermarketSystem.Application.Inventory.ReturnedPendingStocktake;

namespace SupermarketSystem.Application.Inventory.ApproveStocktake;

public sealed record ApproveStocktakeCommand(Guid StocktakeId);

public sealed record ApproveStocktakeAppliedCorrectionDto(Guid ProductId, decimal Variance, bool WentNegative);

public sealed record ApproveStocktakeResponse(
    Guid StocktakeId,
    string StocktakeNumber,
    IReadOnlyList<ApproveStocktakeAppliedCorrectionDto> AppliedCorrections);

/// <summary>
/// الخطوة الوحيدة بدورة حياة الجرد اللي فيها Stock فعليًا يتغيّر —
/// بمعاملة قاعدة بيانات واحدة، كل التصحيحات تلتزم سوا أو ولا وحدة.
///
/// الاتجاهان مختلفان تقنيًا وليس بالصدفة:
///  - زيادة (الجرد لقى أكتر من المتوقع): IStockOperations.IncreaseAsync.
///  - نقصان (الجرد لقى أقل من المتوقع): IStockOperations.TryDecreaseAsync
///    الذري — **نفس آلية خصم البيع بالضبط**، لأنه فعليًا نفس المخاطرة:
///    اعتماد الجرد ممكن يتزامن مع بيعة حقيقية شغّالة على نفس المنتج بنفس
///    اللحظة. استخدام أي آلية تانية (تحميل-تعديل-حفظ) كان رح يرجّع نفس
///    ثغرة التزامن اللي بنينا كل التصميم لتفاديها بـD7.
///  - يحترم إعداد AllowNegativeStock نفسه (لو التصحيح نزل الرصيد تحت
///    الصفر ومسموح، بيكمل ويُعلَّم WentNegative — لا يوقف الاعتماد).
///
/// StockMovement تتطلب ProductUnitId (وحدة الحركة) — الجرد بيعدّ بالوحدة
/// الأساسية دائمًا (Stock.QuantityOnHand نفسها بالوحدة الأساسية أصلًا، لا
/// خيار وحدة وقت العدّ)، فوحدات كل المنتجات المعنية تُجلَب دفعة وحدة قبل
/// الحلقة (لا استعلام لكل صنف داخلها).
///
/// ترتيب القفل صنف ← دفعة، نفس البيع - غير هيك بيعة متزامنة بتعلق معه (deadlock).
/// </summary>
public sealed class ApproveStocktakeHandler
{
    private readonly IApplicationDbContext _context;
    private readonly IStockOperations _stockOperations;
    private readonly ITransactionalExecutor _transactionalExecutor;
    private readonly ISettingsProvider _settingsProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly INotificationDispatcher _notificationDispatcher;

    public ApproveStocktakeHandler(
        IApplicationDbContext context,
        IStockOperations stockOperations,
        ITransactionalExecutor transactionalExecutor,
        ISettingsProvider settingsProvider,
        ICurrentUserContext currentUser,
        IDateTimeProvider dateTimeProvider,
        INotificationDispatcher notificationDispatcher)
    {
        _notificationDispatcher = notificationDispatcher;
        _context = context;
        _stockOperations = stockOperations;
        _transactionalExecutor = transactionalExecutor;
        _settingsProvider = settingsProvider;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
    }

    public async Task<Result<ApproveStocktakeResponse>> HandleAsync(
        ApproveStocktakeCommand command, CancellationToken cancellationToken)
    {
        var stocktake = await _context.Stocktakes
            .Include(s => s.Items)
            .FirstOrDefaultAsync(s => s.Id == command.StocktakeId, cancellationToken);

        if (stocktake is null)
        {
            return Result.Failure<ApproveStocktakeResponse>(
                Error.NotFound("Stocktake.NotFound", $"الجرد '{command.StocktakeId}' غير موجود."));
        }

        if (stocktake.Status != StocktakeStatus.Completed)
        {
            return Result.Failure<ApproveStocktakeResponse>(
                Error.BusinessRule("Stocktake.NotCompleted", $"لا يمكن اعتماد جرد بحالة {stocktake.Status}؛ يجب إكماله أولًا."));
        }

        // وحدة أساسية لكل منتج معني — دفعة واحدة، لا استعلام داخل الحلقة.
        var productIds = stocktake.Items.Where(i => i.CountedAtUtc is not null).Select(i => i.ProductId).Distinct().ToList();
        var baseUnitByProduct = await _context.ProductUnits.AsNoTracking()
            .Where(u => productIds.Contains(u.ProductId) && u.IsBaseUnit)
            .ToDictionaryAsync(u => u.ProductId, u => u.Id, cancellationToken);

        var allowNegativeStock = await _settingsProvider.GetBoolAsync(
            InventorySettingsKeys.AllowNegativeStock, defaultValue: true, cancellationToken);

        var actorUserId = _currentUser.UserId ?? User.SystemUserId;
        var occurredAtUtc = _dateTimeProvider.UtcNow;

        var result = await _transactionalExecutor.ExecuteAsync<ApproveStocktakeResponse>(async ct =>
        {
            // اعتماد جردين لنفس الفرع بنفس اللحظة: بلا القفل ولا واحد بيشوف تصحيح التاني ونفس الفرق بينطرح مرتين (نفس قفل التقفيل).
            await _context.BranchDocumentSequences.IgnoreQueryFilters()
                .Where(q => q.BranchId == stocktake.BranchId && q.DocumentType == DocumentType.StockTransfer)
                .ExecuteUpdateAsync(u => u.SetProperty(q => q.CurrentValue, q => q.CurrentValue), ct);

            await ReconcileWithOtherStocktakesAsync(stocktake, ct);
            var variantItems = stocktake.Items.Where(i => i.VarianceQuantity is not 0 and not null)
                .OrderBy(i => i.ProductId).ThenBy(i => i.ProductBatchId).ToList();

            var appliedCorrections = new List<ApproveStocktakeAppliedCorrectionDto>();
            var movements = new List<StockMovement>();

            foreach (var item in variantItems)
            {
                if (!baseUnitByProduct.TryGetValue(item.ProductId, out var unitId))
                {
                    return Result.Failure<ApproveStocktakeResponse>(Error.BusinessRule(
                        "Stocktake.NoBaseUnit", $"المنتج '{item.ProductId}' ليس له وحدة أساسية معرَّفة."));
                }

                var variance = item.VarianceQuantity!.Value;

                if (variance > 0)
                {
                    await _stockOperations.IncreaseAsync(item.ProductId, stocktake.BranchId, item.ProductBatchId, variance, ct);

                    movements.Add(new StockMovement(
                        item.ProductId, stocktake.BranchId, unitId, item.ProductBatchId,
                        variance, MovementType.StocktakeCorrectionIncrease, reason: $"جرد {stocktake.StocktakeNumber}",
                        occurredAtUtc, actorUserId, StockMovementReferenceType.StocktakeItem, item.Id));

                    appliedCorrections.Add(new ApproveStocktakeAppliedCorrectionDto(item.ProductId, variance, WentNegative: false));
                }
                else
                {
                    var decreaseAmount = Math.Abs(variance);
                    var outcome = await _stockOperations.TryDecreaseAsync(
                        item.ProductId, stocktake.BranchId, item.ProductBatchId, decreaseAmount, allowNegativeStock, ct);

                    if (outcome == StockDecrementOutcome.Failed)
                    {
                        return Result.Failure<ApproveStocktakeResponse>(Error.BusinessRule(
                            "Stocktake.NegativeStockNotAllowed",
                            $"تعذّر اعتماد تصحيح المنتج '{item.ProductId}' — المخزون السالب غير مسموح حاليًا."));
                    }

                    movements.Add(new StockMovement(
                        item.ProductId, stocktake.BranchId, unitId, item.ProductBatchId,
                        decreaseAmount, MovementType.StocktakeCorrectionDecrease, reason: $"جرد {stocktake.StocktakeNumber}",
                        occurredAtUtc, actorUserId, StockMovementReferenceType.StocktakeItem, item.Id));

                    appliedCorrections.Add(new ApproveStocktakeAppliedCorrectionDto(
                        item.ProductId, variance, WentNegative: outcome == StockDecrementOutcome.SucceededWentNegative));
                }
            }

            stocktake.Approve(actorUserId, occurredAtUtc);

            _context.StockMovements.AddRange(movements);
            await _context.SaveChangesAsync(ct);

            return Result.Success(new ApproveStocktakeResponse(stocktake.Id, stocktake.StocktakeNumber, appliedCorrections));
        }, cancellationToken);

        // نقص بالجرد = بضاعة طلعت بلا بيع ولا تسجيل - أوضح إشارة سرقة بالمخزون.
        var shortages = result.IsSuccess
            ? result.Value.AppliedCorrections.Where(c => c.Variance < 0).ToList()
            : new List<ApproveStocktakeAppliedCorrectionDto>();
        if (shortages.Count > 0)
        {
            var lines = new List<string>();
            foreach (var shortage in shortages)
            {
                var productName = await AlertText.ProductNameAsync(_context, shortage.ProductId, cancellationToken);
                lines.Add($"- {productName}: ناقص {Math.Abs(shortage.Variance):0.###}");
            }

            var branchName = await AlertText.BranchNameAsync(_context, stocktake.BranchId, cancellationToken);
            await _notificationDispatcher.NotifyAsync(
                $"نقص بالجرد — {stocktake.StocktakeNumber}",
                $"الفرع: {branchName}\n{string.Join("\n", lines)}\nالقيمة بتنحسب خسارة بكشف الربح الشهري.",
                cancellationToken,
                NotificationSeverity.Critical,
                link: $"/stocktakes/{stocktake.Id}");
        }

        // فائض بالجرد = بيزيد الربح وأنصبة الشركاء بكشف الشهر (القيمة بتنحسب ربح). مهما كان صغير بنبّه (§1.6: سماح مع تعليم)،
        // وفوق حد من الإعدادات بنصعّد لخطير - مساعد الأدمن عنده صلاحية الاعتماد، فعدّ بزيادة ما بيمرّ بصمت (27/10/2026، ثغرة #8).
        var surpluses = result.IsSuccess
            ? result.Value.AppliedCorrections.Where(c => c.Variance > 0).ToList()
            : new List<ApproveStocktakeAppliedCorrectionDto>();
        if (surpluses.Count > 0)
        {
            await NotifySurplusAsync(stocktake.Id, stocktake.StocktakeNumber, stocktake.BranchId, surpluses, cancellationToken);
        }

        if (result.IsSuccess && result.Value.AppliedCorrections.Count > 0)
        {
            await NotifyVarianceOnRecentlyReturnedAsync(stocktake, result.Value.AppliedCorrections, cancellationToken);
        }

        return result;
    }

    private async Task NotifySurplusAsync(
        Guid stocktakeId, string stocktakeNumber, Guid branchId, IReadOnlyList<ApproveStocktakeAppliedCorrectionDto> surpluses,
        CancellationToken cancellationToken)
    {
        var margin = await EstimatedCost.LoadMarginPercentAsync(_settingsProvider, cancellationToken);
        var now = _dateTimeProvider.UtcNow;
        var costs = await MovementUnitCosts.LoadWithEstimatesAsync(
            _context, surpluses.Select(s => (s.ProductId, (Guid?)null, now)).ToList(), now, cancellationToken, branchId, margin);

        var total = 0m;
        var lines = new List<string>();
        foreach (var surplus in surpluses)
        {
            var productName = await AlertText.ProductNameAsync(_context, surplus.ProductId, cancellationToken);
            var unitCost = costs.UnitCostOf(surplus.ProductId, null, now);
            var value = unitCost is { } cost ? surplus.Variance * cost : (decimal?)null;
            total += value ?? 0m;
            lines.Add($"- {productName}: زايد {surplus.Variance:0.###}" + (value is { } v ? $" (≈ {v:0.000} د.أ)" : " (تكلفة غير معروفة)"));
        }

        var criticalValue = await _settingsProvider.GetDecimalAsync(
            InventorySettingsKeys.StocktakeSurplusCriticalValue, InventorySettingsKeys.DefaultStocktakeSurplusCriticalValue, cancellationToken);
        var branchName = await AlertText.BranchNameAsync(_context, branchId, cancellationToken);
        await _notificationDispatcher.NotifyAsync(
            $"فائض بالجرد — {stocktakeNumber}",
            $"الفرع: {branchName}\n{string.Join("\n", lines)}\nالفائض بينحسب ربح بكشف الشهر (وبيزيد أنصبة الشركاء) — تأكد من صحة العدّ.",
            cancellationToken,
            criticalValue > 0 && total >= criticalValue ? NotificationSeverity.Critical : NotificationSeverity.Warning,
            link: $"/stocktakes/{stocktakeId}");
    }

    /// <summary>
    /// ضد الإرجاع الوهمي (28/9/2026): فرق بمادة إلها إرجاع بعد آخر عدّ إلها (وقبل عدّها بهالجرد) = تنبيه عالي الأولوية
    /// مربوط بفواتير الإرجاع والكاشير اللي سجّلها. نقص = الإشارة الأقوى (الإرجاع رجّع بضاعة بالسستم ما رجعت فعليًا)؛
    /// زيادة بمادة مرتجعة بتنذكر بنفس التنبيه بس لحالها بتكون متوسطة. فشل هون ما بيأثر عالاعتماد (صار أصلًا).
    /// </summary>
    private async Task NotifyVarianceOnRecentlyReturnedAsync(
        Stocktake stocktake, IReadOnlyList<ApproveStocktakeAppliedCorrectionDto> corrections, CancellationToken cancellationToken)
    {
        var productIds = corrections.Select(c => c.ProductId).Distinct().ToList();
        var pending = await ReturnedPendingStocktakeCalculator.CalculateAsync(
            _context, _dateTimeProvider.UtcNow, stocktake.BranchId, productIds, excludeStocktakeId: stocktake.Id, cancellationToken);
        if (pending.Count == 0)
        {
            return;
        }

        var countedAtByProduct = stocktake.Items
            .Where(i => i.CountedAtUtc != null)
            .GroupBy(i => i.ProductId)
            .ToDictionary(g => g.Key, g => g.Max(i => i.CountedAtUtc!.Value));

        var lines = new List<string>();
        var anyShortage = false;
        string? linkSaleNumber = null;
        foreach (var correction in corrections.GroupBy(c => c.ProductId).Select(g => new { ProductId = g.Key, Variance = g.Sum(c => c.Variance) }))
        {
            var item = pending.FirstOrDefault(p => p.ProductId == correction.ProductId);
            if (item is null || correction.Variance == 0)
            {
                continue;
            }

            // إرجاع بعد عدّ المادة بهالجرد ما انشمل بالعدّ - ما إلو علاقة بالفرق.
            var returns = countedAtByProduct.TryGetValue(correction.ProductId, out var countedAt)
                ? item.Returns.Where(r => r.ReturnedAtUtc <= countedAt).ToList()
                : item.Returns.ToList();
            if (returns.Count == 0)
            {
                continue;
            }

            anyShortage |= correction.Variance < 0;
            linkSaleNumber ??= returns[0].OriginalSaleInvoiceNumber;
            var direction = correction.Variance < 0 ? $"ناقص {Math.Abs(correction.Variance):0.###}" : $"زايد {correction.Variance:0.###}";
            lines.Add($"- {item.ProductName}: {direction} · مرتجع منها {returns.Sum(r => r.QuantityBase):0.###} من آخر جرد:");
            lines.AddRange(returns.Select(r =>
                $"    {r.ReturnInvoiceNumber} (فاتورة {r.OriginalSaleInvoiceNumber}) — {r.QuantityBase:0.###} — {r.CashierName} — {r.ReturnedAtUtc:yyyy-MM-dd HH:mm} UTC"));
        }

        if (lines.Count == 0)
        {
            return;
        }

        var branchName = await AlertText.BranchNameAsync(_context, stocktake.BranchId, cancellationToken);
        await _notificationDispatcher.NotifyAsync(
            $"فرق جرد بمادة مرتجعة — {stocktake.StocktakeNumber}",
            $"الفرع: {branchName}\n{string.Join("\n", lines)}\n" +
            (anyShortage ? "النقص بمادة مرتجعة ممكن يعني إرجاع وهمي (البضاعة ما رجعت فعليًا) - راجع الإرجاع مع الكاشير والكاميرا." : "راجع الإرجاع - ممكن انرجعت بضاعة زيادة عن المسجّل."),
            cancellationToken,
            anyShortage ? NotificationSeverity.Critical : NotificationSeverity.Warning,
            link: linkSaleNumber is null ? $"/stocktakes/{stocktake.Id}" : $"/returns?search={Uri.EscapeDataString(linkSaleNumber)}");
    }

    /// <summary>
    /// جردين مفتوحين لنفس الصنف. عدّ أحدث منه انعتمد = هو الصح، وهالعدّ القديم ما بيصحّح إشي (قبل كان بيرجّع اللي صحّحه الأحدث:
    /// رصيد زايد وفائض وهمي بكشف الربح، انمسك 30/12/2026). عدّ أقدم انعتمد بعد ما انعدّ الصنف هون = تصحيحه بينضاف للمتوقع عشان ما يتطبّق مرتين.
    /// </summary>
    private async Task ReconcileWithOtherStocktakesAsync(Stocktake stocktake, CancellationToken cancellationToken)
    {
        var counted = stocktake.Items.Where(i => i.CountedAtUtc is not null).ToList();
        if (counted.Count == 0)
        {
            return;
        }

        var productIds = counted.Select(i => i.ProductId).Distinct().ToList();
        var firstCountAtUtc = counted.Min(i => i.CountedAtUtc!.Value);

        var newerCounts = await _context.Stocktakes.AsNoTracking()
            .Where(s => s.BranchId == stocktake.BranchId && s.Id != stocktake.Id && s.Status == StocktakeStatus.Approved)
            .SelectMany(s => s.Items)
            .Where(i => productIds.Contains(i.ProductId) && i.CountedAtUtc > firstCountAtUtc)
            .Select(i => new { i.ProductId, i.ProductBatchId, i.CountedAtUtc })
            .ToListAsync(cancellationToken);

        var corrections = await _context.StockMovements.AsNoTracking()
            .Where(m => m.BranchId == stocktake.BranchId && productIds.Contains(m.ProductId) && m.OccurredAtUtc > firstCountAtUtc
                && (m.MovementType == MovementType.StocktakeCorrectionIncrease || m.MovementType == MovementType.StocktakeCorrectionDecrease))
            .Select(m => new { m.ProductId, m.ProductBatchId, m.MovementType, m.QuantityBase, m.OccurredAtUtc })
            .ToListAsync(cancellationToken);

        foreach (var item in counted)
        {
            if (newerCounts.Any(c => c.ProductId == item.ProductId && c.ProductBatchId == item.ProductBatchId && c.CountedAtUtc > item.CountedAtUtc))
            {
                item.SupersedeByNewerCount();
                continue;
            }

            var net = corrections
                .Where(c => c.ProductId == item.ProductId && c.ProductBatchId == item.ProductBatchId && c.OccurredAtUtc > item.CountedAtUtc)
                .Sum(c => c.MovementType == MovementType.StocktakeCorrectionIncrease ? c.QuantityBase : -c.QuantityBase);
            if (net != 0)
            {
                item.AbsorbLaterCorrections(net);
            }
        }
    }
}
