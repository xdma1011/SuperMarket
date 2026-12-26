using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Common.Costing;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Partners;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Sales.Common;
using SupermarketSystem.Application.Sales.CompleteSale;
using SupermarketSystem.Domain.CashManagement;
using SupermarketSystem.Domain.Common;
using SupermarketSystem.Domain.Identity;
using SupermarketSystem.Domain.Inventory;
using SupermarketSystem.Domain.Payments;
using SupermarketSystem.Domain.Sales;

namespace SupermarketSystem.Application.Sales.ProcessReturn;

public sealed record ProcessReturnItemDto(Guid SaleInvoiceItemId, decimal Quantity);

public sealed record ProcessReturnPaymentDto(Guid PaymentMethodId, decimal Amount, string? ExternalReference, Guid ClientRequestId);

public sealed record ProcessReturnCommand(
    Guid OriginalSaleInvoiceId,
    Guid ClientRequestId,
    ReturnReason Reason,
    string? Notes,
    IReadOnlyList<ProcessReturnItemDto> Items,
    IReadOnlyList<ProcessReturnPaymentDto> Refunds);

public sealed record ProcessReturnResponse(
    Guid ReturnInvoiceId,
    string InvoiceNumber,
    decimal TotalAmount,
    decimal TotalRefundedAmount,
    SaleInvoiceStatus OriginalInvoiceNewStatus,
    bool WasReplay,
    IReadOnlyList<string> ReviewFlags);

public static class ProcessReturnValidator
{
    public static Error? Validate(ProcessReturnCommand command)
    {
        if (command.OriginalSaleInvoiceId == Guid.Empty)
        {
            return Error.Validation("Return.OriginalInvoiceRequired", "الفاتورة الأصلية مطلوبة.");
        }

        if (command.ClientRequestId == Guid.Empty)
        {
            return Error.Validation("Return.ClientRequestIdRequired", "مفتاح الطلب (idempotency) مطلوب.");
        }

        if (command.Items.Count == 0)
        {
            return Error.Validation("Return.ItemsRequired", "يجب تحديد صنف واحد على الأقل للإرجاع.");
        }

        foreach (var item in command.Items)
        {
            if (item.SaleInvoiceItemId == Guid.Empty)
            {
                return Error.Validation("Return.ItemRequired", "كل سطر إرجاع يحتاج سطر بيع أصلي.");
            }

            if (!MoneyInputPolicy.IsStorableQuantity(item.Quantity))
            {
                return Error.Validation("Return.QuantityInvalid", "كمية الإرجاع لازم تكون موجبة.");
            }
        }

        if (command.Items.Select(i => i.SaleInvoiceItemId).Distinct().Count() != command.Items.Count)
        {
            return Error.Validation("Return.DuplicateItem", "لا يمكن تكرار نفس سطر البيع أكثر من مرة بنفس الإرجاع.");
        }

        foreach (var refund in command.Refunds)
        {
            if (refund.PaymentMethodId == Guid.Empty)
            {
                return Error.Validation("Return.RefundMethodRequired", "كل استرجاع يحتاج طريقة دفع.");
            }

            if (refund.Amount <= 0)
            {
                return Error.Validation("Return.RefundAmountInvalid", "مبلغ الاسترجاع لازم يكون موجبًا.");
            }

            if (refund.ClientRequestId == Guid.Empty)
            {
                return Error.Validation("Return.RefundClientRequestIdRequired", "كل استرجاع يحتاج مفتاح طلب.");
            }
        }

        if (command.Refunds.Select(r => r.ClientRequestId).Distinct().Count() != command.Refunds.Count)
        {
            return Error.Validation("Return.DuplicateRefundRequestId", "مفاتيح طلبات الاسترجاع لازم تكون فريدة.");
        }

        return null;
    }
}

/// <summary>
/// معالجة إرجاع من زبون — أعقد عملية بالنظام بعد البيع نفسه.
///
/// ═══════════════════════════════════════════════════════════════════
/// ملاحظتان أساسيتان على التصميم:
/// ═══════════════════════════════════════════════════════════════════
///
/// 1) الكميات محروسة ذريًا (ISaleInvoiceOperations)، لا بالذاكرة.
///    إرجاعان متزامنان لنفس السطر لا يقدروا الاثنين ينجحوا. الفحص
///    بالذاكرة (SaleInvoiceItem.RecordReturn) موجود كطبقة ثانية، لكنه
///    ليس الحارس الفعلي هون.
///
/// 2) القيمة تُؤخذ من *لقطة البيع الأصلية* (صافي السطر بعد الخصومات)، لا من
///    سعر المنتج الحالي. لو تغيّر سعر المنتج بعد البيعة، الزبون يسترجع
///    بالضبط ما دفعه، لا أكثر ولا أقل — وهذا هو المقصود بـ"الفاتورة
///    المكتملة حقيقة تاريخية".
///
/// الإرجاع لا ينتظر موافقة أحد: الفحوصات السياسية كلها فورية من إعدادات
/// مخزّنة، والرفض جواب نهائي لحظي. الإرجاع بقيمة عالية أو باسترجاع
/// بطريقة مختلفة عن الأصل *يُنفَّذ ويُعلَّم للمراجعة*، لا يُمنع.
/// </summary>
public sealed class ProcessReturnHandler
{
    private readonly IApplicationDbContext _context;
    private readonly IDocumentNumberGenerator _documentNumberGenerator;
    private readonly ISaleInvoiceOperations _saleInvoiceOperations;
    private readonly ITransactionalExecutor _transactionalExecutor;
    private readonly IStockOperations _stockOperations;
    private readonly IPosPolicyService _posPolicyService;
    private readonly INotificationDispatcher _notificationDispatcher;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;

    public ProcessReturnHandler(
        IApplicationDbContext context,
        IDocumentNumberGenerator documentNumberGenerator,
        ISaleInvoiceOperations saleInvoiceOperations,
        ITransactionalExecutor transactionalExecutor,
        IStockOperations stockOperations,
        IPosPolicyService posPolicyService,
        INotificationDispatcher notificationDispatcher,
        ICurrentUserContext currentUser,
        IDateTimeProvider dateTimeProvider)
    {
        _context = context;
        _documentNumberGenerator = documentNumberGenerator;
        _saleInvoiceOperations = saleInvoiceOperations;
        _transactionalExecutor = transactionalExecutor;
        _stockOperations = stockOperations;
        _posPolicyService = posPolicyService;
        _notificationDispatcher = notificationDispatcher;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
    }

    public async Task<Result<ProcessReturnResponse>> HandleAsync(ProcessReturnCommand command, CancellationToken cancellationToken)
    {
        var validationError = ProcessReturnValidator.Validate(command);
        if (validationError is not null)
        {
            return Result.Failure<ProcessReturnResponse>(validationError);
        }

        // === 1. Idempotency: هل هذا الإرجاع بالذات مسجَّل أصلًا؟ ===
        var replay = await _context.ReturnInvoices.AsNoTracking()
            .Where(r => r.ClientRequestId == command.ClientRequestId)
            .Select(r => new { r.Id, r.InvoiceNumber, r.TotalAmount, r.TotalRefundedAmount, r.OriginalSaleInvoiceId })
            .FirstOrDefaultAsync(cancellationToken);

        if (replay is not null)
        {
            var originalStatus = await _context.SaleInvoices.AsNoTracking()
                .Where(s => s.Id == replay.OriginalSaleInvoiceId)
                .Select(s => s.Status)
                .FirstAsync(cancellationToken);

            return Result.Success(new ProcessReturnResponse(
                replay.Id, replay.InvoiceNumber, replay.TotalAmount, replay.TotalRefundedAmount,
                originalStatus, WasReplay: true, Array.Empty<string>()));
        }

        // === 2. الفاتورة الأصلية وأسطرها ===
        var originalInvoice = await _context.SaleInvoices
            .Include(s => s.Items)
            .Include(s => s.Payments)
            .FirstOrDefaultAsync(s => s.Id == command.OriginalSaleInvoiceId, cancellationToken);

        if (originalInvoice is null)
        {
            return Result.Failure<ProcessReturnResponse>(
                Error.NotFound("Return.OriginalInvoiceNotFound", $"الفاتورة '{command.OriginalSaleInvoiceId}' غير موجودة."));
        }

        if (originalInvoice.Status is SaleInvoiceStatus.Voided or SaleInvoiceStatus.FullyReturned)
        {
            return Result.Failure<ProcessReturnResponse>(Error.BusinessRule(
                "Return.InvoiceNotReturnable", $"لا يمكن الإرجاع على فاتورة بحالة {originalInvoice.Status}."));
        }

        var saleItemsById = originalInvoice.Items.ToDictionary(i => i.Id);

        foreach (var requested in command.Items)
        {
            if (!saleItemsById.TryGetValue(requested.SaleInvoiceItemId, out var saleItem))
            {
                return Result.Failure<ProcessReturnResponse>(Error.Validation(
                    "Return.ItemNotInInvoice", $"السطر '{requested.SaleInvoiceItemId}' لا ينتمي لهذه الفاتورة."));
            }

            // فحص مبكر ودّي — الحارس الفعلي هو الجملة الذرية جوّا المعاملة.
            if (saleItem.QuantityReturned + requested.Quantity > saleItem.Quantity)
            {
                return Result.Failure<ProcessReturnResponse>(Error.BusinessRule(
                    "Return.ExceedsSoldQuantity",
                    $"كمية الإرجاع تتجاوز المتبقي من الكمية المباعة للسطر '{requested.SaleInvoiceItemId}'."));
            }
        }

        // === 3. الحساب من لقطة البيع الأصلية بعد كل الخصومات، لا من الأسعار الحالية ولا من سعر ما قبل الخصم ===
        var netTotals = originalInvoice.NetLineTotals();
        var returnValues = command.Items
            .GroupBy(i => i.SaleInvoiceItemId)
            .ToDictionary(g => g.Key, g => SaleInvoice.ReturnValue(
                netTotals[g.Key], saleItemsById[g.Key].Quantity, saleItemsById[g.Key].QuantityReturned, g.Sum(x => x.Quantity)));
        var returnTotal = returnValues.Values.Sum();
        var refundsTotal = command.Refunds.Sum(r => r.Amount);

        if (refundsTotal > returnTotal)
        {
            return Result.Failure<ProcessReturnResponse>(Error.BusinessRule(
                "Return.RefundExceedsReturnTotal",
                $"مجموع الاسترجاع ({refundsTotal}) يتجاوز قيمة الإرجاع ({returnTotal})."));
        }

        // بيع بالدين: قيمة المرتجع بتنقّص الدين أول (قرار صاحب المشروع 23/12/2026)، والزبون بيسترجع بس اللي زاد عن دينه.
        var debtBefore = originalInvoice.RemainingDebt;
        var maxRefund = Math.Max(0m, returnTotal - debtBefore);
        if (refundsTotal > maxRefund)
        {
            return Result.Failure<ProcessReturnResponse>(Error.BusinessRule(
                "Return.RefundExceedsAmountPaid",
                $"على الفاتورة دين {debtBefore:0.000} د.أ، والمرتجع بينقّص الدين أول - أقصى مبلغ بيرجع للزبون {maxRefund:0.000}."));
        }

        var reviewFlags = new List<string>();
        if (MoneyInputPolicy.Round(maxRefund - refundsTotal) > 0)
        {
            reviewFlags.Add($"الزبون استرجع {refundsTotal:0.000} بس من أصل {maxRefund:0.000} بتطلعله - الفرق {maxRefund - refundsTotal:0.000} ما انصرف.");
        }

        // === 4. فحوصات السياسة — كلها فورية، بلا انتظار ===
        var returnDecision = await _posPolicyService.EvaluateAsync(
            PosOperation.ProcessReturn, returnTotal, comparisonBase: null, cancellationToken);

        if (!returnDecision.IsAllowed)
        {
            return Result.Failure<ProcessReturnResponse>(
                Error.Forbidden("Return.Denied", returnDecision.Reason ?? "الإرجاع غير مسموح حاليًا."));
        }

        if (returnDecision.RequiresReview && returnDecision.Reason is not null)
        {
            reviewFlags.Add(returnDecision.Reason);
        }

        // الاسترجاع بطريقة غير طريقة الدفع الأصلية — الحالة الوحيدة اللي
        // بتخلق فجوة حقيقية بين الدرج والبنك (§16.10). مسموحة أو ممنوعة
        // حسب الإعداد، وبكل الأحوال تُعلَّم لو انسمحت.
        // المقارنة بالمبلغ لكل طريقة (المدفوع فيها ناقص اللي ترجّع فيها قبل)، مش بوجودها بس: فاتورة 1 كاش + 99 فيزا كانت ترجّع 100 كاش من الدرج.
        var refundableByMethod = await SaleRefundability.LoadAsync(_context, originalInvoice, cancellationToken);
        var refundMethodIds = command.Refunds.Select(r => r.PaymentMethodId).Distinct().ToList();
        var hasCrossMethodRefund = command.Refunds.GroupBy(r => r.PaymentMethodId)
            .Any(g => g.Sum(r => r.Amount) > MoneyInputPolicy.Round(refundableByMethod.GetValueOrDefault(g.Key)));

        if (hasCrossMethodRefund)
        {
            var crossDecision = await _posPolicyService.EvaluateAsync(PosOperation.CrossMethodRefund, cancellationToken);

            if (!crossDecision.IsAllowed)
            {
                return Result.Failure<ProcessReturnResponse>(
                    Error.Forbidden("Return.CrossMethodRefundDenied", crossDecision.Reason ?? "الاسترجاع بطريقة دفع مختلفة غير مسموح."));
            }

            if (crossDecision.Reason is not null)
            {
                reviewFlags.Add(crossDecision.Reason);
            }
        }

        // === 5. طرق الاسترجاع لازم تكون موجودة وفعّالة ===
        var refundMethods = await _context.PaymentMethods.AsNoTracking()
            .Where(pm => refundMethodIds.Contains(pm.Id))
            .Select(pm => new { pm.Id, pm.Name, pm.IsActive, pm.AffectsCashDrawer, pm.RequiresExternalReference })
            .ToDictionaryAsync(pm => pm.Id, cancellationToken);

        foreach (var refund in command.Refunds)
        {
            if (!refundMethods.TryGetValue(refund.PaymentMethodId, out var method))
            {
                return Result.Failure<ProcessReturnResponse>(
                    Error.NotFound("Return.PaymentMethodNotFound", $"طريقة الدفع '{refund.PaymentMethodId}' غير موجودة."));
            }

            if (!method.IsActive)
            {
                return Result.Failure<ProcessReturnResponse>(
                    Error.BusinessRule("Return.PaymentMethodInactive", $"طريقة الدفع '{method.Name}' لم تعد فعّالة."));
            }

        }

        // === 6. الوحدات (لتحويل الكمية للوحدة الأساسية عند إرجاع المخزون) ===
        var unitIds = command.Items.Select(i => saleItemsById[i.SaleInvoiceItemId].ProductUnitId).Distinct().ToList();
        var unitFactors = await _context.ProductUnits.AsNoTracking()
            .Where(u => unitIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.ConversionFactorToBase, cancellationToken);

        // الدفعة الأصلية لكل سطر — من حركة المخزون الأصلية، مش من سطر
        // الفاتورة (SaleInvoiceItem ما بتخزّن ProductBatchId إطلاقًا).
        // نفس اكتشاف D9 بالضبط: البضاعة لازم ترجع للدفعة اللي طلعت منها.
        var saleItemIds = command.Items.Select(i => i.SaleInvoiceItemId).ToList();
        var originalMovements = await _context.StockMovements.AsNoTracking()
            .Where(m => m.ReferenceType == StockMovementReferenceType.SaleInvoiceItem
                        && saleItemIds.Contains(m.ReferenceId)
                        && m.MovementType == MovementType.SaleOut)
            .ToListAsync(cancellationToken);

        var batchBySaleItem = originalMovements
            .GroupBy(m => m.ReferenceId)
            .ToDictionary(g => g.Key, g => g.First().ProductBatchId);

        var invoiceNumber = await _documentNumberGenerator.GetNextNumberAsync(
            originalInvoice.BranchId, DocumentType.ReturnInvoice, cancellationToken);

        var actorUserId = _currentUser.UserId ?? User.SystemUserId;
        var occurredAtUtc = _dateTimeProvider.UtcNow;

        // === 7. الجزء الذري ===
        var result = await _transactionalExecutor.ExecuteAsync<ProcessReturnResponse>(async ct =>
        {
            // الحارس الذري أولًا — أكثر خطوة احتمالًا للفشل. بترتيب ثابت (سطر البيع) عشان إرجاعين متزامنين لنفس الفاتورة ما يتقفلوا ببعض.
            foreach (var requested in command.Items.OrderBy(i => i.SaleInvoiceItemId))
            {
                var recorded = await _saleInvoiceOperations.TryRecordReturnedQuantityAsync(
                    requested.SaleInvoiceItemId, requested.Quantity, ct);

                if (!recorded)
                {
                    return Result.Failure<ProcessReturnResponse>(Error.BusinessRule(
                        "Return.ExceedsSoldQuantity",
                        "كمية الإرجاع تتجاوز المتبقي من الكمية المباعة (ربما سُجِّل إرجاع آخر للسطر نفسه بنفس اللحظة)."));
                }
            }

            var returnInvoice = new ReturnInvoice(
                originalInvoice.BranchId, invoiceNumber, command.ClientRequestId,
                originalInvoice.Id, command.Reason, command.Notes);

            var movements = new List<StockMovement>();

            // ترتيب قفل مخزون ثابت (صنف ← دفعة) - راجع CompleteSaleCommand؛ بدونه إرجاع وبيع بنفس الصنفين بترتيب معاكس ممكن يتقفلوا.
            foreach (var requested in command.Items
                         .OrderBy(i => saleItemsById[i.SaleInvoiceItemId].ProductId)
                         .ThenBy(i => batchBySaleItem.GetValueOrDefault(i.SaleInvoiceItemId)))
            {
                var saleItem = saleItemsById[requested.SaleInvoiceItemId];

                returnInvoice.AddItem(
                    saleItem.Id, saleItem.ProductId, saleItem.ProductUnitId,
                    requested.Quantity, saleItem.UnitPriceSnapshot, returnValues[saleItem.Id]);

                var quantityBase = requested.Quantity * unitFactors[saleItem.ProductUnitId];
                var batchId = batchBySaleItem.GetValueOrDefault(saleItem.Id);

                await _stockOperations.IncreaseAsync(saleItem.ProductId, originalInvoice.BranchId, batchId, quantityBase, ct);

                movements.Add(new StockMovement(
                    saleItem.ProductId, originalInvoice.BranchId, saleItem.ProductUnitId, batchId,
                    quantityBase, MovementType.ReturnIn, $"إرجاع {invoiceNumber}",
                    occurredAtUtc, actorUserId, StockMovementReferenceType.SaleInvoiceItem, saleItem.Id));
            }

            // بتكلفتها وقت البيع - نفس التكلفة اللي بتنشال من تكلفة المبيعات بالكشف.
            var returnedLines = command.Items.Select(i => (
                i.SaleInvoiceItemId, batchBySaleItem.GetValueOrDefault(i.SaleInvoiceItemId), i.Quantity,
                i.Quantity * unitFactors[saleItemsById[i.SaleInvoiceItemId].ProductUnitId])).ToList();
            await BatchCostBlender.ApplyReturnsAsync(_context, SaleUnitCosts.ReturnedToBatches(originalInvoice.Items, returnedLines), occurredAtUtc, ct);
            var correctedProducts = await NegativeStockCosts.CorrectedProductsAsync(_context, originalInvoice.BranchId, originalInvoice.Items, ct);
            await ShelfCostRecorder.ApplyAsync(
                _context, originalInvoice.BranchId, SaleUnitCosts.ReturnedToShelf(originalInvoice.Items, returnedLines, correctedProducts), occurredAtUtc, ct, isReturn: true);

            var cashMovements = new List<CashDrawerLog>();

            foreach (var refund in command.Refunds)
            {
                var refundPayment = returnInvoice.AddPayment(
                    refund.PaymentMethodId, refund.Amount, actorUserId,
                    originalInvoice.BranchId,
                    refundMethods[refund.PaymentMethodId].RequiresExternalReference && string.IsNullOrWhiteSpace(refund.ExternalReference)
                        ? CompleteSaleHandler.MissingExternalReference
                        : refund.ExternalReference,
                    refund.ClientRequestId);

                if (refundMethods[refund.PaymentMethodId].AffectsCashDrawer)
                {
                    cashMovements.Add(new CashDrawerLog(
                        originalInvoice.BranchId,
                        CashDrawerMovementType.ReturnCashOut,
                        refund.Amount,
                        CashDrawerReferenceType.ReturnInvoicePayment,
                        refundPayment.Id,
                        actorUserId,
                        occurredAtUtc));
                }
            }

            // === تحديث حالة الفاتورة الأصلية ===
            // القيم الطازجة تُقرأ من قاعدة البيانات بعد التحديثات الذرية —
            // الكيانات المحمّلة بالذاكرة قديمة الآن (ExecuteUpdate بيتجاوز
            // متتبِّع التغييرات عمدًا)، فالاعتماد عليها هون بيعطي حالة غلط.
            var freshQuantities = await _context.SaleInvoiceItems.AsNoTracking()
                .Where(i => i.SaleInvoiceId == originalInvoice.Id)
                .Select(i => new { i.Id, i.Quantity, i.QuantityReturned })
                .ToListAsync(ct);

            var allFullyReturned = freshQuantities.All(i => i.QuantityReturned >= i.Quantity);

            originalInvoice.RegisterReturn(returnInvoice.TotalAmount, returnInvoice.TotalRefundedAmount, allFullyReturned);

            _context.ReturnInvoices.Add(returnInvoice);
            _context.StockMovements.AddRange(movements);
            _context.CashDrawerLogs.AddRange(cashMovements);

            await _context.SaveChangesAsync(ct);

            return Result.Success(new ProcessReturnResponse(
                returnInvoice.Id, returnInvoice.InvoiceNumber, returnInvoice.TotalAmount,
                returnInvoice.TotalRefundedAmount, originalInvoice.Status, WasReplay: false, reviewFlags));
        }, cancellationToken);

        // التنبيه بعد الالتزام فقط. كل إرجاع بينبّه (مش بس المعلَّم): الإرجاع الوهمي - تسجيل
        // إرجاع ما صار وأخذ المصاري - هو بالضبط الخوف اللي حكى عنه صاحب المشروع، والتنبيه
        // الفوري بيخلّيه يطابق الإرجاع مع البضاعة الفعلية وهي لسه قريبة.
        if (result.IsSuccess && !result.Value.WasReplay)
        {
            var cashier = await AlertText.UserNameAsync(_context, _currentUser.UserId, cancellationToken);
            var branchName = await AlertText.BranchNameAsync(_context, originalInvoice.BranchId, cancellationToken);
            var flags = result.Value.ReviewFlags.Count > 0
                ? $"\n⚠️ {string.Join("\n⚠️ ", result.Value.ReviewFlags)}"
                : "";
            await _notificationDispatcher.NotifyAsync(
                $"إرجاع — {result.Value.InvoiceNumber}",
                $"الفرع: {branchName}\nالكاشير: {cashier}\nالفاتورة الأصلية: {originalInvoice.InvoiceNumber}\n" +
                $"قيمة الإرجاع: {result.Value.TotalAmount:0.000} - المسترجع للزبون: {result.Value.TotalRefundedAmount:0.000}{(debtBefore > 0 ? $" - نقص من الدين: {Math.Min(debtBefore, returnTotal):0.000}" : "")}\n" +
                $"السبب: {AlertText.ReturnReason(command.Reason)}{(string.IsNullOrWhiteSpace(command.Notes) ? "" : $" - {command.Notes}")}" +
                flags,
                cancellationToken,
                result.Value.ReviewFlags.Count > 0 ? NotificationSeverity.Critical : NotificationSeverity.Warning,
                link: $"/returns?search={Uri.EscapeDataString(originalInvoice.InvoiceNumber)}");

            // إرجاع من فاتورة شهر نزل كشفه = صافي إيراد هالشهر تغيّر والكشف صار قديم (بند 2 بالمراجعة النقدية).
            var (invoiceYear, invoiceMonth) = await PartnerStatementStaleness.LocalMonthAsync(_context, originalInvoice.CreatedAtUtc, cancellationToken);
            await PartnerStatementStaleness.MarkAndNotifyAsync(
                _context, _notificationDispatcher, _dateTimeProvider.UtcNow, originalInvoice.BranchId,
                new[] { (invoiceYear, invoiceMonth) },
                $"انرجّع جزء من فاتورة {originalInvoice.InvoiceNumber} ({result.Value.TotalAmount:0.000} د.أ) من هالشهر بعد نزول الكشف.", cancellationToken);
        }

        return result;
    }
}
