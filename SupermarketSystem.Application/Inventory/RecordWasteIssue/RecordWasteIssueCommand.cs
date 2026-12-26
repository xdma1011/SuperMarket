using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.Inventory;

namespace SupermarketSystem.Application.Inventory.RecordWasteIssue;

public static class WasteSettingsKeys
{
    /// <summary>
    /// حد الكمية اليومي (لكل منتج، مجموع كل الفروع) قبل ما تُعلَّم عملية
    /// تلف/هلاك تلقائيًا للمراجعة الإدارية - نفس فلسفة
    /// ComplimentarySettingsKeys.DailyReviewThresholdQuantity بالضبط، بس
    /// مفتاح إعداد مستقل (تلف وضيافة معدَّلان بشكل مستقل غالبًا).
    /// </summary>
    public const string DailyReviewThresholdQuantity = "Waste.DailyReviewThresholdQuantity";
}

public sealed record RecordWasteIssueCommand(
    Guid ProductId,
    Guid ProductUnitId,
    Guid BranchId,
    decimal Quantity,
    WasteReason Reason,
    string? Notes,
    bool IsReplacedBySupplier = false,
    // صنف متتبَّع دفعات: الدفعة التالفة. null = أقرب صلاحية أولًا (OutgoingBatchAllocation).
    Guid? ProductBatchId = null,
    // مفتاح المحاولة (§3.2): بينحفظ بـStockMovement.ReferenceId، فإعادة الإرسال بعد انقطاع ما بتخصم المخزون مرتين.
    Guid? ClientRequestId = null);

public sealed record RecordWasteIssueResponse(Guid StockMovementId, decimal QuantityBase, bool FlaggedForReview);

/// <summary>
/// "تلف/هلاك" — بضاعة خرجت من المخزون بسبب تلف فعلي، منفصلة تصنيفًا عن
/// الضيافة (RecordComplimentaryIssueHandler) رغم تشابه الآلية تمامًا -
/// راجع تعليق MovementType.WasteOut بالـDomain. بخلاف الضيافة، أي منتج
/// قابل للتلف (لا حاجة لعلم تفعيل مسبق زي IsComplimentaryAllowed).
///
/// "سماح مع مراجعة": نفس آلية الضيافة بالضبط، بس بعتبة مستقلة
/// (WasteSettingsKeys.DailyReviewThresholdQuantity) ومجمَّعة على
/// MovementType.WasteOut فقط (لا تختلط بعدّاد الضيافة).
///
/// IsReplacedBySupplier: الشركة عوّضت البضاعة - حبة طلعت وحبة رجعت، فالمخزون ما بيتغيّر (قرار صاحب المشروع 26/12/2026؛ قبلها كان بينقص،
/// وإدخال البديل بعدها كان ينفخ الربح بقيمته). بيتسجّل بسجل التلف ومعه حركة رجوع بنفس الكمية والدفعة، وما بينحسب خسارة.
/// </summary>
public sealed class RecordWasteIssueHandler
{
    private readonly IApplicationDbContext _context;
    private readonly IStockOperations _stockOperations;
    private readonly ITransactionalExecutor _transactionalExecutor;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ISettingsProvider _settingsProvider;
    private readonly INotificationDispatcher _notificationDispatcher;

    public RecordWasteIssueHandler(
        IApplicationDbContext context,
        IStockOperations stockOperations,
        ITransactionalExecutor transactionalExecutor,
        ICurrentUserContext currentUser,
        IDateTimeProvider dateTimeProvider,
        ISettingsProvider settingsProvider,
        INotificationDispatcher notificationDispatcher)
    {
        _notificationDispatcher = notificationDispatcher;
        _context = context;
        _stockOperations = stockOperations;
        _transactionalExecutor = transactionalExecutor;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
        _settingsProvider = settingsProvider;
    }

    public async Task<Result<RecordWasteIssueResponse>> HandleAsync(
        RecordWasteIssueCommand command, CancellationToken cancellationToken)
    {
        if (!MoneyInputPolicy.IsStorableQuantity(command.Quantity))
        {
            return Result.Failure<RecordWasteIssueResponse>(
                Error.Validation("Waste.QuantityMustBePositive", "الكمية يجب أن تكون موجبة."));
        }

        if (await FindReplayAsync(command, cancellationToken) is { } earlier)
        {
            return Result.Success(earlier);
        }

        var productUnit = await _context.ProductUnits
            .FirstOrDefaultAsync(u => u.Id == command.ProductUnitId && u.ProductId == command.ProductId, cancellationToken);

        if (productUnit is null)
        {
            return Result.Failure<RecordWasteIssueResponse>(
                Error.NotFound("Waste.UnitNotFound", "وحدة المنتج المحددة غير موجودة."));
        }

        if (command.ProductBatchId is { } requestedBatchId
            && !await OutgoingBatchAllocation.BatchBelongsAsync(_context, requestedBatchId, command.ProductId, command.BranchId, cancellationToken))
        {
            return Result.Failure<RecordWasteIssueResponse>(
                Error.Validation("Waste.BatchMismatch", "الدفعة المختارة مش لهالصنف بهالفرع."));
        }

        var userId = _currentUser.UserId
            ?? throw new InvalidOperationException("لا يمكن تسجيل تلف/هلاك بلا هوية مستخدم مصادَق عليها.");

        var quantityBase = command.Quantity * productUnit.ConversionFactorToBase;
        var occurredAtUtc = _dateTimeProvider.UtcNow;

        var threshold = await _settingsProvider.GetDecimalAsync(
            WasteSettingsKeys.DailyReviewThresholdQuantity, defaultValue: 10m, cancellationToken);

        var since = occurredAtUtc.AddHours(-24);
        var alreadyRecorded = false;

        var result = await _transactionalExecutor.ExecuteAsync<RecordWasteIssueResponse>(async ct =>
        {
            var allocation = await OutgoingBatchAllocation.AllocateAsync(
                _context, command.ProductId, command.BranchId, command.ProductBatchId, quantityBase, ct);
            var referenceId = command.ClientRequestId ?? Guid.NewGuid();
            var batches = new List<(Guid? BatchId, decimal Quantity)>();

            foreach (var (batchId, batchQuantity) in allocation)
            {
                var outcome = await _stockOperations.TryDecreaseAsync(
                    command.ProductId, command.BranchId, batchId, batchQuantity, allowNegative: true, ct);

                if (outcome == StockDecrementOutcome.Failed)
                {
                    return Result.Failure<RecordWasteIssueResponse>(
                        Error.BusinessRule("Waste.InsufficientStock", "المخزون غير كافٍ لهذا المنتج بهذا الفرع."));
                }

                if (command.IsReplacedBySupplier)
                {
                    await _stockOperations.IncreaseAsync(command.ProductId, command.BranchId, batchId, batchQuantity, ct);
                }

                batches.Add((batchId, batchQuantity));
            }

            // بعد الخصم عمدًا: صف المخزون مقفول هلق، فالعمليات المتزامنة على نفس الصنف بتستنى بعض وكل وحدة بتشوف اللي قبلها
            // (كانت بتنحسب قبل المعاملة، فـ6 عمليات سوا بيتجاوزوا الحد بلا ولا علامة - انمسك 23/12/2026).
            if (await FindReplayAsync(command, ct) is not null)
            {
                alreadyRecorded = true;
                return Result.Failure<RecordWasteIssueResponse>(Error.Conflict("Waste.AlreadyRecorded", "هاي العملية انسجّلت قبل."));
            }

            var recentQuantity = await _context.StockMovements.AsNoTracking()
                .Where(m => m.ProductId == command.ProductId
                    && m.MovementType == MovementType.WasteOut
                    && m.OccurredAtUtc >= since)
                .SumAsync(m => m.QuantityBase, ct);
            var needsReview = (recentQuantity + quantityBase) > threshold;

            var movements = new List<StockMovement>();
            foreach (var (batchId, batchQuantity) in batches)
            {
                movements.Add(new StockMovement(
                    command.ProductId,
                    command.BranchId,
                    command.ProductUnitId,
                    batchId,
                    batchQuantity,
                    MovementType.WasteOut,
                    reason: command.Notes,
                    occurredAtUtc,
                    userId,
                    StockMovementReferenceType.ManualAdjustment,
                    referenceId,
                    needsReview: needsReview,
                    wasteReason: command.Reason,
                    isReplacedBySupplier: command.IsReplacedBySupplier));
            }

            var replacements = !command.IsReplacedBySupplier
                ? new List<StockMovement>()
                : batches.Select(b => new StockMovement(
                    command.ProductId, command.BranchId, command.ProductUnitId, b.BatchId, b.Quantity, MovementType.AdjustmentIn,
                    "بديل تالف من الشركة", occurredAtUtc, userId, StockMovementReferenceType.ManualAdjustment, referenceId)).ToList();

            _context.StockMovements.AddRange(movements);
            _context.StockMovements.AddRange(replacements);
            await _context.SaveChangesAsync(ct);

            return Result.Success(new RecordWasteIssueResponse(movements[0].Id, quantityBase, needsReview));
        }, cancellationToken);

        if (alreadyRecorded && await FindReplayAsync(command, cancellationToken) is { } replay)
        {
            return Result.Success(replay);
        }

        // فوق الحد اليومي = بينبّه فورًا (مش بس بقائمة المراجعات)، "سماح مع مراجعة" §1.6 - العملية
        // نجحت، بس خروج بضاعة بلا بيع بكمية كبيرة هو باب سرقة لازم صاحب المحل يشوفه.
        if (result.IsSuccess && result.Value.FlaggedForReview)
        {
            var productName = await AlertText.ProductNameAsync(_context, command.ProductId, cancellationToken);
            var branchName = await AlertText.BranchNameAsync(_context, command.BranchId, cancellationToken);
            var actor = await AlertText.UserNameAsync(_context, _currentUser.UserId, cancellationToken);
            await _notificationDispatcher.NotifyAsync(
                $"تلف فوق الحد اليومي — {productName}",
                $"الفرع: {branchName}\nسجّلها: {actor}\nالكمية: {result.Value.QuantityBase:0.###} (مجموع آخر 24 ساعة تجاوز الحد {threshold:0.###})" + $"\nالسبب: {AlertText.WasteReason(command.Reason)}" +
                (string.IsNullOrWhiteSpace(command.Notes) ? "" : $"\nملاحظة: {command.Notes}"),
                cancellationToken,
                NotificationSeverity.Warning,
                link: "/reviews");
        }

        return result;
    }

    /// <summary>نفس المفتاح انسجّل قبل = نفس النتيجة الأصلية، بلا خصم تاني.</summary>
    private async Task<RecordWasteIssueResponse?> FindReplayAsync(RecordWasteIssueCommand command, CancellationToken cancellationToken)
    {
        if (command.ClientRequestId is not { } requestId)
        {
            return null;
        }

        var movements = await _context.StockMovements.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.ReferenceType == StockMovementReferenceType.ManualAdjustment && m.ReferenceId == requestId
                && m.MovementType == MovementType.WasteOut && m.ProductId == command.ProductId && m.BranchId == command.BranchId)
            .Select(m => new { m.Id, m.QuantityBase, m.NeedsReview })
            .ToListAsync(cancellationToken);
        return movements.Count == 0
            ? null
            : new RecordWasteIssueResponse(movements[0].Id, movements.Sum(m => m.QuantityBase), movements.Any(m => m.NeedsReview));
    }
}