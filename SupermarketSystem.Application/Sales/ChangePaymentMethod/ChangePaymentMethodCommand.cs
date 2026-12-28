using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.CashManagement;
using SupermarketSystem.Domain.Common;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Domain.Payments;
using SupermarketSystem.Domain.Sales;

namespace SupermarketSystem.Application.Sales.ChangePaymentMethod;

public sealed record ChangePaymentMethodCommand(
    Guid SaleInvoiceId, Guid PaymentId, Guid PaymentMethodId, string? ExternalReference, Guid ClientRequestId);

public sealed record ChangePaymentMethodResponse(
    Guid PaymentId, string InvoiceNumber, string FromMethod, string ToMethod, decimal Amount, bool WasReplay = false);

/// <summary>
/// الكاشير كبس كاش والزبون دفع كليك (أو العكس) - 28/12/2026. الدفعة القديمة بتنعكس وبتنكتب وحدة جديدة بنفس المبلغ والمعاملة؛ الفاتورة
/// والمخزون والربح ما بيتغيّروا.
/// - قبل التقفيل بس، للكل: بعده الصندوق انعدّ وتسلّم، وأي نقل كان رح يطلع فرق وهمي على الوردية الجاية. الفرق بينتفسّر من صفحة التقفيل.
/// - الكاشير لفواتيره هو بس (Returns.Review = لأي فاتورة).
/// - كاش لغير كاش هو باب السرقة (قبض كاش وأخده والصندوق مطابق): رقم العملية إلزامي + تنبيه. وكل نقل بيطلع بملخّص الوردية.
/// </summary>
public sealed class ChangePaymentMethodHandler
{
    /// <summary>بداية ReversedReason لهالدفعات - ملخّص الوردية بيميّزها عن دفعات الفواتير الملغاة.</summary>
    public const string ReasonPrefix = "تغيير طريقة الدفع: ";

    private const int MaxReferenceLength = 200;

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ITransactionalExecutor _transactionalExecutor;
    private readonly IPermissionChecker _permissionChecker;
    private readonly IPosPolicyService _posPolicyService;
    private readonly INotificationDispatcher _notificationDispatcher;

    public ChangePaymentMethodHandler(
        IApplicationDbContext context, ICurrentUserContext currentUser, IDateTimeProvider dateTimeProvider, ITransactionalExecutor transactionalExecutor,
        IPermissionChecker permissionChecker, IPosPolicyService posPolicyService, INotificationDispatcher notificationDispatcher)
    {
        _context = context;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
        _transactionalExecutor = transactionalExecutor;
        _permissionChecker = permissionChecker;
        _posPolicyService = posPolicyService;
        _notificationDispatcher = notificationDispatcher;
    }

    public async Task<Result<ChangePaymentMethodResponse>> HandleAsync(ChangePaymentMethodCommand command, CancellationToken cancellationToken)
    {
        if (command.ClientRequestId == Guid.Empty)
        {
            return Fail(Error.Validation("PaymentChange.ClientRequestIdRequired", "رقم الطلب ناقص. حدّث الصفحة وجرّب مرة تانية."));
        }

        var reference = string.IsNullOrWhiteSpace(command.ExternalReference) ? null : command.ExternalReference.Trim();
        if (reference is { Length: > MaxReferenceLength })
        {
            return Fail(Error.Validation("PaymentChange.ReferenceTooLong", $"رقم العملية أطول من {MaxReferenceLength} حرف."));
        }

        var policy = await _posPolicyService.EvaluateAsync(PosOperation.ReversePayment, cancellationToken);
        if (!policy.IsAllowed)
        {
            return Fail(Error.Forbidden("PaymentChange.Denied", policy.Reason ?? "تغيير طريقة الدفع موقوف من الإعدادات."));
        }

        var userId = _currentUser.UserId ?? throw new InvalidOperationException("لا يمكن تغيير دفعة بلا هوية مستخدم مصادَق عليها.");
        var canReview = await _permissionChecker.HasPermissionAsync(userId, PermissionCodes.ReturnsReview, cancellationToken);
        var branchId = await _context.SaleInvoices.AsNoTracking()
            .Where(s => s.Id == command.SaleInvoiceId).Select(s => (Guid?)s.BranchId).FirstOrDefaultAsync(cancellationToken);
        if (branchId is null)
        {
            return Fail(Error.NotFound("PaymentChange.InvoiceNotFound", "الفاتورة مش موجودة."));
        }

        var saved = await _transactionalExecutor.ExecuteAsync<Outcome>(async ct =>
        {
            // نفس قفل التقفيل: نقل بنص التقفيل كان ممكن ينحسب بالورديتين أو ولا بوحدة.
            await _context.BranchDocumentSequences.IgnoreQueryFilters()
                .Where(q => q.BranchId == branchId && q.DocumentType == DocumentType.StockTransfer)
                .ExecuteUpdateAsync(u => u.SetProperty(q => q.CurrentValue, q => q.CurrentValue), ct);
            return await ChangeAsync(command, reference, branchId.Value, userId, canReview, ct);
        }, cancellationToken);

        if (saved.IsSuccess && !saved.Value.Response.WasReplay && saved.Value.FromCash)
        {
            await NotifyAsync(saved.Value.Response, reference!, branchId.Value, userId, cancellationToken);
        }

        return saved.IsSuccess ? Result.Success(saved.Value.Response) : Fail(saved.Error!);
    }

    private async Task<Result<Outcome>> ChangeAsync(
        ChangePaymentMethodCommand command, string? reference, Guid branchId, Guid userId, bool canReview, CancellationToken cancellationToken)
    {
        var methods = await _context.PaymentMethods.AsNoTracking().ToDictionaryAsync(m => m.Id, cancellationToken);
        string Title(Guid id) => methods.TryGetValue(id, out var m) ? AlertText.PaymentMethod(m.Name) : "—";

        var invoice = await _context.SaleInvoices.Include(s => s.Payments).FirstAsync(s => s.Id == command.SaleInvoiceId, cancellationToken);
        var replay = await _context.SaleInvoicePayments.AsNoTracking().FirstOrDefaultAsync(p => p.ClientRequestId == command.ClientRequestId, cancellationToken);
        if (replay is not null)
        {
            return replay.SaleInvoiceId != invoice.Id
                ? Result.Failure<Outcome>(Error.Conflict("PaymentChange.DuplicateRequest", "رقم الطلب مستعمل لدفعة تانية. حدّث الصفحة وجرّب."))
                : Result.Success(new Outcome(
                    new ChangePaymentMethodResponse(
                        replay.Id, invoice.InvoiceNumber, Title(invoice.Payments.FirstOrDefault(p => p.Id == command.PaymentId)?.PaymentMethodId ?? Guid.Empty),
                        Title(replay.PaymentMethodId), replay.Amount, WasReplay: true),
                    false));
        }

        var payment = invoice.Payments.FirstOrDefault(p => p.Id == command.PaymentId);
        if (payment is null || payment.Status != PaymentStatus.Completed)
        {
            return Result.Failure<Outcome>(Error.NotFound("PaymentChange.PaymentNotFound", "الدفعة مش موجودة أو تغيّرت قبل. افتح الفاتورة من جديد."));
        }

        // مرتجع الفاتورة مسقوف بالمدفوع بكل طريقة: نقل دفعة بعد الإرجاع كان بيكسر الحد.
        if (invoice.Status != SaleInvoiceStatus.Completed || invoice.TotalReturnedAmount > 0)
        {
            return Result.Failure<Outcome>(Error.BusinessRule("PaymentChange.InvoiceNotOpen", "ما بتتغيّر طريقة الدفع لفاتورة ملغاة أو عليها إرجاع."));
        }

        if (!canReview && invoice.CreatedByUserId != userId)
        {
            return Result.Failure<Outcome>(Error.Forbidden("PaymentChange.NotOwnInvoice", "هاي فاتورة كاشير تاني. اللي باعها أو الإدارة بيغيّروها."));
        }

        if (!methods.TryGetValue(command.PaymentMethodId, out var to) || !to.IsActive)
        {
            return Result.Failure<Outcome>(Error.NotFound("PaymentChange.MethodNotFound", "طريقة الدفع مش موجودة أو موقوفة."));
        }

        if (to.Id == payment.PaymentMethodId)
        {
            return Result.Failure<Outcome>(Error.Validation("PaymentChange.SameMethod", $"الدفعة أصلًا {Title(to.Id)}."));
        }

        var fromCash = methods[payment.PaymentMethodId].AffectsCashDrawer;
        if (fromCash && !to.AffectsCashDrawer && reference is null)
        {
            return Result.Failure<Outcome>(Error.Validation("PaymentChange.ReferenceRequired", $"اكتب رقم عملية الـ{Title(to.Id)} عشان الإدارة تطابقها مع البنك."));
        }

        var closedAfter = await _context.CashClosings.AsNoTracking().AnyAsync(c => c.BranchId == branchId && c.ClosedAtUtc >= payment.CreatedAtUtc, cancellationToken);
        if (closedAfter)
        {
            return Result.Failure<Outcome>(Error.BusinessRule(
                "PaymentChange.ShiftClosed", "الوردية تقفّلت، والصندوق انعدّ على هالأساس. الإدارة بتفسّر الفرق من صفحة تقفيل الصندوق."));
        }

        var now = _dateTimeProvider.UtcNow;
        invoice.ReversePayment(payment.Id, userId, now, $"{ReasonPrefix}{Title(payment.PaymentMethodId)} ← {Title(to.Id)}");
        var created = invoice.AddPayment(to.Id, payment.Amount, userId, branchId, reference, command.ClientRequestId);
        _context.SaleInvoicePayments.Add(created);
        if (fromCash)
        {
            _context.CashDrawerLogs.Add(new CashDrawerLog(
                branchId, CashDrawerMovementType.PaymentReversalCashOut, payment.Amount, CashDrawerReferenceType.SaleInvoicePayment, payment.Id, userId, now));
        }

        if (to.AffectsCashDrawer)
        {
            _context.CashDrawerLogs.Add(new CashDrawerLog(
                branchId, CashDrawerMovementType.SaleCashIn, created.Amount, CashDrawerReferenceType.SaleInvoicePayment, created.Id, userId, now));
        }

        await _context.SaveChangesAsync(cancellationToken);
        return Result.Success(new Outcome(
            new ChangePaymentMethodResponse(created.Id, invoice.InvoiceNumber, Title(payment.PaymentMethodId), Title(to.Id), created.Amount),
            fromCash && !to.AffectsCashDrawer));
    }

    private async Task NotifyAsync(ChangePaymentMethodResponse change, string reference, Guid branchId, Guid userId, CancellationToken cancellationToken)
    {
        // رقم مكرر = على الأغلب مخترَع أو لعملية تانية. تعليم مش منع (§1.6).
        var usedOn = await _context.SaleInvoicePayments.AsNoTracking()
            .Where(p => p.ExternalReference == reference && p.Id != change.PaymentId && p.Status == PaymentStatus.Completed)
            .Join(_context.SaleInvoices, p => p.SaleInvoiceId, s => s.Id, (p, s) => s.InvoiceNumber)
            .FirstOrDefaultAsync(cancellationToken);
        await _notificationDispatcher.NotifyAsync(
            $"نقل دفعة من كاش — {change.InvoiceNumber}",
            $"الفرع: {await AlertText.BranchNameAsync(_context, branchId, cancellationToken)}\n" +
            $"غيّرها: {await AlertText.UserNameAsync(_context, userId, cancellationToken)}\n" +
            $"المبلغ: {change.Amount:0.000} من {change.FromMethod} لـ{change.ToMethod}\nرقم العملية: {reference}\n" +
            (usedOn is null ? "" : $"انتبه: نفس الرقم مكتوب على الفاتورة {usedOn}.\n") +
            "تأكد إنها وصلت بكشف البنك: المطلوب من الصندوق نزل بهالمبلغ.",
            cancellationToken,
            usedOn is null ? NotificationSeverity.Warning : NotificationSeverity.Critical,
            link: $"/sales?search={Uri.EscapeDataString(change.InvoiceNumber)}");
    }

    private static Result<ChangePaymentMethodResponse> Fail(Error error) => Result.Failure<ChangePaymentMethodResponse>(error);

    private sealed record Outcome(ChangePaymentMethodResponse Response, bool FromCash);
}
