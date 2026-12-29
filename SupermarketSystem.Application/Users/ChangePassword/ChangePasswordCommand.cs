using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Authentication.Login;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.Identity;

namespace SupermarketSystem.Application.Users.ChangePassword;

/// <summary>المستخدم بيغيّر كلمة سره هو (لازم يعرف الحالية).</summary>
public sealed record ChangeOwnPasswordCommand(string CurrentPassword, string NewPassword);

/// <summary>مدير المستخدمين بيحط كلمة سر جديدة لموظف نسي كلمته.</summary>
public sealed record ResetUserPasswordCommand(Guid UserId, string NewPassword);

/// <summary>
/// تغيير كلمة السر - كانت بلا أي طريقة بالنظام، حتى الأدمن الأول. كل جلسات الحساب بتنلغى (غير الجلسة الحالية لما يغيّرها صاحبها):
/// لو كلمة السر القديمة تسرّبت، اللي دخل فيها بيطلع. التخمين من جلسة مفتوحة بينعدّ بنفس قفل الدخول (UserLoginLog).
/// </summary>
public sealed class ChangePasswordHandler
{
    public const int MinLength = 6;

    private readonly IApplicationDbContext _context;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ISettingsProvider _settingsProvider;

    public ChangePasswordHandler(
        IApplicationDbContext context, IPasswordHasher passwordHasher, ICurrentUserContext currentUser,
        IDateTimeProvider dateTimeProvider, ISettingsProvider settingsProvider)
    {
        _context = context;
        _passwordHasher = passwordHasher;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
        _settingsProvider = settingsProvider;
    }

    public async Task<Result> HandleAsync(ChangeOwnPasswordCommand command, Guid? currentSessionId, CancellationToken cancellationToken)
    {
        if (Validate(command.NewPassword) is { } validationError)
        {
            return Result.Failure(validationError);
        }

        var confirmed = await ConfirmCurrentPasswordAsync(command.CurrentPassword, cancellationToken);
        return confirmed.IsFailure
            ? Result.Failure(confirmed.Error!)
            : await ApplyAsync(confirmed.Value, command.NewPassword, currentSessionId, cancellationToken);
    }

    /// <summary>تأكيد كلمة السر الحالية قبل إجراء حسّاس على الحساب (تغييرها، تفعيل بصمة). الغلط بينعدّ بقفل الدخول.</summary>
    public async Task<Result<User>> ConfirmCurrentPasswordAsync(string? password, CancellationToken cancellationToken)
    {
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == _currentUser.UserId, cancellationToken);
        if (user is null || string.IsNullOrWhiteSpace(user.PasswordHash))
        {
            return Result.Failure<User>(Error.NotFound("User.NotFound", "المستخدم غير موجود."));
        }

        var now = _dateTimeProvider.UtcNow;
        if (await IsLockedOutAsync(user.Id, now, cancellationToken))
        {
            return Result.Failure<User>(Error.Forbidden("Auth.AccountLocked", "محاولات غلط كتير - استنى شوي وجرّب مرة تانية."));
        }

        if (string.IsNullOrEmpty(password)
            || _passwordHasher.Verify(password, user.PasswordHash) == PasswordVerificationOutcome.Failed)
        {
            _context.UserLoginLogs.Add(new UserLoginLog(user.Id, _currentUser.BranchId, now, false, _currentUser.IpAddress));
            await _context.SaveChangesAsync(cancellationToken);
            return Result.Failure<User>(Error.Validation("User.CurrentPasswordWrong", "كلمة السر الحالية غلط."));
        }

        return Result.Success(user);
    }

    public async Task<Result> HandleAsync(ResetUserPasswordCommand command, CancellationToken cancellationToken)
    {
        if (Validate(command.NewPassword) is { } validationError)
        {
            return Result.Failure(validationError);
        }

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == command.UserId && u.Id != User.SystemUserId, cancellationToken);
        return user is null
            ? Result.Failure(Error.NotFound("User.NotFound", "المستخدم غير موجود."))
            : await ApplyAsync(user, command.NewPassword, keepSessionId: null, cancellationToken);
    }

    /// <summary>نفس القاعدة لإنشاء مستخدم، ولتغيير كلمة سره وتصفيرها.</summary>
    internal static Error? Validate(string? password) =>
        string.IsNullOrWhiteSpace(password) || password.Length < MinLength
            ? Error.Validation("User.PasswordTooShort", $"كلمة السر لازم {MinLength} خانات أو أكتر.")
            : null;

    private async Task<Result> ApplyAsync(User user, string newPassword, Guid? keepSessionId, CancellationToken cancellationToken)
    {
        user.SetPasswordHash(_passwordHasher.Hash(newPassword));

        var now = _dateTimeProvider.UtcNow;
        var sessions = await _context.UserSessions
            .Where(s => s.UserId == user.Id && s.RevokedAtUtc == null && s.ExpiresAtUtc > now && s.Id != keepSessionId)
            .ToListAsync(cancellationToken);
        foreach (var session in sessions)
        {
            session.Revoke(SessionRevocationReason.RevokedByAdministrator, now);
        }

        // بصمة مضافة على حساب مسروق ما لازم تضل تدخّل صاحبها بعد تغيير كلمة السر.
        _context.UserPasskeys.RemoveRange(await _context.UserPasskeys.Where(p => p.UserId == user.Id).ToListAsync(cancellationToken));

        await _context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    private async Task<bool> IsLockedOutAsync(Guid userId, DateTime utcNow, CancellationToken cancellationToken)
    {
        var maxAttempts = (int)await _settingsProvider.GetDecimalAsync(AuthSettingsKeys.MaxFailedLoginAttempts, 5m, cancellationToken);
        if (maxAttempts <= 0)
        {
            return false;
        }

        var recent = await _context.UserLoginLogs.AsNoTracking()
            .Where(l => l.UserId == userId)
            .OrderByDescending(l => l.AttemptedAtUtc)
            .Take(maxAttempts)
            .Select(l => new { l.Success, l.AttemptedAtUtc })
            .ToListAsync(cancellationToken);
        var lockoutMinutes = await _settingsProvider.GetDecimalAsync(AuthSettingsKeys.LockoutDurationMinutes, 15m, cancellationToken);
        return recent.Count >= maxAttempts && recent.All(a => !a.Success)
            && utcNow < recent[0].AttemptedAtUtc.AddMinutes((double)lockoutMinutes);
    }
}
