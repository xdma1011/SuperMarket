using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Purchasing.CompletePurchaseInvoice;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Domain.Purchasing;

namespace SupermarketSystem.Application.Purchasing.PurchaseInvoiceDrafts;

public sealed record CompletePurchaseInvoiceDraftCommand(Guid DraftId);

/// <summary>
/// اعتماد نهائي - يحوّل مسودة PendingReview لفاتورة شراء فعلية، بإعادة
/// استخدام CompletePurchaseInvoiceHandler نفسه (نفس منطق المخزون/الدفعات/
/// التسلسل - صفر تكرار منطق مالي). يرفض الاعتماد لو أي سطر لسا بلا
/// منتج مطابَق أو المورد غير محدَّد - المراجعة يجب تكتمل فعليًا، لا
/// اعتماد جزئي بفاتورة ناقصة.
/// </summary>
public sealed class CompletePurchaseInvoiceDraftHandler
{
    private readonly IApplicationDbContext _context;
    private readonly CompletePurchaseInvoiceHandler _completeInvoiceHandler;
    private readonly ICurrentUserContext _currentUser;
    private readonly ITransactionalExecutor _transactionalExecutor;
    private readonly INotificationDispatcher _notificationDispatcher;

    public CompletePurchaseInvoiceDraftHandler(
        IApplicationDbContext context, CompletePurchaseInvoiceHandler completeInvoiceHandler, ICurrentUserContext currentUser,
        ITransactionalExecutor transactionalExecutor, INotificationDispatcher notificationDispatcher)
    {
        _notificationDispatcher = notificationDispatcher;
        _transactionalExecutor = transactionalExecutor;
        _context = context;
        _completeInvoiceHandler = completeInvoiceHandler;
        _currentUser = currentUser;
    }

    /// <summary>
    /// الفاتورة والمخزون والدفعة وحالة المسودة بمعاملة وحدة: أي فشل بيرجّع الكل، فإعادة المحاولة ما بتكرر فاتورة.
    /// اعتمادين متزامنين لنفس المسودة: التاني بيفشل بـRowVersion المسودة وبتنلغى فاتورته معه.
    /// </summary>
    public async Task<Result<CompletePurchaseInvoiceResponse>> HandleAsync(
        CompletePurchaseInvoiceDraftCommand command, CancellationToken cancellationToken)
    {
        var overpaid = 0m;
        var result = await _transactionalExecutor.ExecuteAsync(async ct =>
        {
            var (completed, extra) = await CompleteAsync(command, ct);
            overpaid = extra;
            return completed;
        }, cancellationToken);

        if (result.IsSuccess && overpaid > 0)
        {
            await _notificationDispatcher.NotifyAsync(
                $"دفعنا للمورد أكتر من الفاتورة — {result.Value.InvoiceNumber}",
                $"وقت رفع صورة الفاتورة انصرف للمورد مبلغ أكبر من مجموعها بعد المراجعة بـ{overpaid:0.000} د.أ.\n" +
                "الفاتورة انحسبت مدفوعة كاملة، والزيادة طالعة من الصندوق - استرجعها من المورد أو صحّح الفاتورة.",
                cancellationToken, NotificationSeverity.Critical, link: "/purchases");
        }

        return result;
    }

    private async Task<(Result<CompletePurchaseInvoiceResponse> Result, decimal Overpaid)> CompleteAsync(
        CompletePurchaseInvoiceDraftCommand command, CancellationToken cancellationToken)
    {
        var overpaid = 0m;
        var draft = await _context.PurchaseInvoiceDrafts
            .FirstOrDefaultAsync(d => d.Id == command.DraftId, cancellationToken);

        if (draft is null)
        {
            return (Result.Failure<CompletePurchaseInvoiceResponse>(
                Error.NotFound("PurchaseInvoiceDraft.NotFound", $"مسودة الفاتورة '{command.DraftId}' غير موجودة.")), 0m);
        }

        if (draft.Status != PurchaseInvoiceDraftStatus.PendingReview)
        {
            return (Result.Failure<CompletePurchaseInvoiceResponse>(Error.BusinessRule(
                "PurchaseInvoiceDraft.NotPendingReview", "لا يمكن اعتماد مسودة فاتورة تم اعتمادها أو تجاهلها مسبقًا.")), 0m);
        }

        if (draft.MatchedSupplierId is not { } supplierId)
        {
            return (Result.Failure<CompletePurchaseInvoiceResponse>(Error.Validation(
                "PurchaseInvoiceDraft.SupplierNotMatched", "لازم تحديد المورد الصحيح قبل الاعتماد.")), 0m);
        }

        var items = PurchaseInvoiceDraftItemsSerializer.Deserialize(draft.ItemsJson);
        if (items.Count == 0)
        {
            return (Result.Failure<CompletePurchaseInvoiceResponse>(
                Error.Validation("PurchaseInvoiceDraft.ItemsRequired", "لازم سطر واحد على الأقل.")), 0m);
        }

        var unmatchedItem = items.FirstOrDefault(i => i.MatchedProductId is null || i.MatchedProductUnitId is null);
        if (unmatchedItem is not null)
        {
            return (Result.Failure<CompletePurchaseInvoiceResponse>(Error.Validation(
                "PurchaseInvoiceDraft.ItemNotMatched",
                $"الصنف \"{unmatchedItem.RawProductName}\" لسا غير مطابَق بمنتج فعلي - اختره يدويًا قبل الاعتماد.")), 0m);
        }

        // سعر ما انقرأ من الصورة ≠ صفر: كان ينحفظ بتكلفة 0، فكل البيعة تطلع ربح والفاتورة ناقصة. بضاعة مجانية = بينكتب 0 صراحة.
        var missingCost = items.FirstOrDefault(i => i.UnitCost is null);
        if (missingCost is not null)
        {
            return (Result.Failure<CompletePurchaseInvoiceResponse>(Error.Validation(
                "PurchaseInvoiceDraft.UnitCostRequired",
                $"الصنف \"{missingCost.RawProductName}\" بلا سعر - اكتب سعره قبل الاعتماد (أو 0 لو بضاعة مجانية).")), 0m);
        }

        var completeItems = items.Select(i =>
        {
            DateOnly? expiry = DateOnly.TryParse(i.NewBatchExpiryDate, out var parsedExpiry) ? parsedExpiry : null;

            return new CompletePurchaseInvoiceItemDto(
                i.MatchedProductId!.Value,
                i.MatchedProductUnitId!.Value,
                i.Quantity,
                i.UnitCost!.Value,
                ExistingProductBatchId: null,
                NewBatchNumber: i.NewBatchNumber,
                NewBatchExpiryDate: expiry);
        }).ToList();

        var completeCommand = new CompletePurchaseInvoiceCommand(
            draft.BranchId,
            supplierId,
            draft.SupplierInvoiceReference,
            completeItems,
            ImageReferences: new[] { draft.ImageReference },
            // المسودة الوحدة = فاتورة وحدة، حتى لو انقطع الاعتماد بالنص وانعاد.
            ClientRequestId: draft.Id);

        var completeResult = await _completeInvoiceHandler.HandleAsync(completeCommand, cancellationToken);
        if (completeResult.IsFailure)
        {
            return (completeResult, 0m);
        }

        draft.MarkCompleted(completeResult.Value.PurchaseInvoiceId);

        // لو حدا دفع كاش للمورد لحظة الرفع (PaidNowAmount)، الفاتورة
        // الحقيقية لسا Received بلا أي دفعة مسجَّلة عليها. نسجّلها هون
        // مباشرة على الـentity (AddPayment)، لا عبر
        // RecordPurchaseInvoicePaymentHandler - لأنه هذاك بيكتب حركة
        // CashDrawerLog جديدة، وحركتنا مكتوبة أصلًا لحظة رفع المسودة
        // (CreatePurchaseInvoiceDraftFromImageHandler). تسجيلها هنا
        // مرتين كان رح يطرح نفس المبلغ من الدرج مرتين وهميًا.
        if (draft.PaidNowAmount is { } paidNowAmount && draft.PaidNowPaymentMethodId is { } paidNowMethodId)
        {
            var invoice = await _context.PurchaseInvoices
                .Include(pi => pi.Payments)
                .FirstAsync(pi => pi.Id == completeResult.Value.PurchaseInvoiceId, cancellationToken);

            var actorUserId = _currentUser.UserId ?? Domain.Identity.User.SystemUserId;

            // المدفوع أكبر من الفاتورة بعد المراجعة: الفاتورة بتتسكّر كاملة والزيادة بتتنبّه. كانت الدفعة تنشال بصمت وتضل الفاتورة "دين"،
            // ولما حدا يسجّلها يدويًا بيطلع نفس الكاش من الدرج مرتين.
            var settled = Math.Min(MoneyInputPolicy.SettleAmount(paidNowAmount, invoice.TotalAmount), invoice.TotalAmount);
            if (settled > 0)
            {
                var payment = invoice.AddPayment(
                    paidNowMethodId, settled, actorUserId, invoice.BranchId,
                    externalReference: "AI-Draft-PaidNow", clientRequestId: draft.Id);
                // صريح: دفعة على فاتورة محفوظة أصلًا بيعتبرها EF تعديل (409) لو ما انضافت هيك - راجع RecordPurchaseInvoicePayment.
                _context.PurchaseInvoicePayments.Add(payment);
            }

            overpaid = MoneyInputPolicy.Round(paidNowAmount - invoice.TotalAmount);
        }

        await _context.SaveChangesAsync(cancellationToken);

        return (completeResult, overpaid);
    }
}
