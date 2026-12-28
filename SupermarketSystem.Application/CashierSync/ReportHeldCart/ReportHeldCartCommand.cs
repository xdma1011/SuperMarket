using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.Audit;

namespace SupermarketSystem.Application.CashierSync.ReportHeldCart;

public enum HeldCartOutcome
{
    /// <summary>انحذفت أو تفرّغت بلا بيع.</summary>
    Discarded = 1,

    /// <summary>انباعت بأقل من مبلغها وقت التعليق.</summary>
    SoldForLess = 2,

    /// <summary>ضلت معلّقة لحد التقفيل.</summary>
    LeftAtClosing = 3
}

public sealed record ReportHeldCartCommand(
    Guid CartId, Guid BranchId, HeldCartOutcome Outcome, decimal Total, decimal? SoldTotal, string? Items, string? Note,
    Guid? CashierUserId, DateTime HeldAtUtc, DateTime OccurredAtUtc);

public sealed record ReportHeldCartResponse(bool WasReplay);

/// <summary>
/// الكاشير بيعلّق الفاتورة، بيقبض كاش، وبعدها بيحذفها: ما كان إلها أي أثر (28/12/2026). مش بيع ولا حركة مصاري، فبتنحفظ بسجل التدقيق بس
/// (بلا جدول جديد)، و<c>ShiftWatchSummary</c> بيجمّعها مع التقفيل. الكاشير بيحفظها على الجهاز وبيبعتها لما يجي النت.
/// </summary>
public sealed class ReportHeldCartHandler
{
    public const string AuditEntityType = "HeldCart";
    private const decimal MaxTotal = 1_000_000m;
    private const int MaxTextLength = 500;

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;

    public ReportHeldCartHandler(IApplicationDbContext context, ICurrentUserContext currentUser, IDateTimeProvider dateTimeProvider)
    {
        _context = context;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
    }

    public async Task<Result<ReportHeldCartResponse>> HandleAsync(ReportHeldCartCommand command, CancellationToken cancellationToken)
    {
        if (command.CartId == Guid.Empty || !Enum.IsDefined(command.Outcome)
            || command.Total is < 0 or > MaxTotal || command.SoldTotal is < 0 or > MaxTotal
            || command.Items is { Length: > MaxTextLength } || command.Note is { Length: > MaxTextLength })
        {
            return Result.Failure<ReportHeldCartResponse>(Error.Validation("HeldCart.Invalid", "بيانات الفاتورة المعلّقة مش صحيحة."));
        }

        if (!_currentUser.IsCrossBranchAccessAllowed && _currentUser.BranchId != command.BranchId)
        {
            return Result.Failure<ReportHeldCartResponse>(Error.Forbidden("HeldCart.BranchNotAllowed", "ما بتقدر تسجّل لفرع غير فرعك."));
        }

        if (!await _context.Branches.AsNoTracking().AnyAsync(b => b.Id == command.BranchId, cancellationToken))
        {
            return Result.Failure<ReportHeldCartResponse>(Error.NotFound("HeldCart.BranchNotFound", "الفرع غير موجود."));
        }

        // نفس البلاغ مرتين (رد ضاع) = نفس النص بالحرف.
        var values = JsonSerializer.Serialize(command);
        var known = await _context.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == AuditEntityType && a.EntityId == command.CartId).Select(a => a.NewValues).ToListAsync(cancellationToken);
        if (known.Contains(values))
        {
            return Result.Success(new ReportHeldCartResponse(true));
        }

        _context.AuditLogs.Add(new AuditLog(
            _currentUser.UserId, command.BranchId, AuditEntityType, command.CartId, AuditAction.Deleted, null, values,
            _currentUser.CorrelationId, _currentUser.IpAddress, _dateTimeProvider.UtcNow));
        await _context.SaveChangesAsync(cancellationToken);
        return Result.Success(new ReportHeldCartResponse(false));
    }
}
