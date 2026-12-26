using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Authentication.Login;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Users.ChangePassword;
using SupermarketSystem.Domain.Identity;
using SupermarketSystem.Domain.Notifications;

namespace SupermarketSystem.Application.Authentication.Passkeys;

// =====================================================================================
// دخول لوحة الإدارة بالبصمة/الوجه (23/12/2026، طلب صاحب المشروع):
//   - تفعيل: مستخدم داخل بيأكّد كلمة سره ← تحدّي مربوط فيه ← الجهاز بيعمل مفتاح وبيبعت العام منه.
//   - دخول: تحدّي ← الجهاز بيوقّعه بعد البصمة ← نفس جلسة الدخول العادي بالضبط (LoginHandler.IssueSessionAsync).
//   - تغيير كلمة السر (من صاحبها أو من المدير) بيمسح كل بصمات الحساب - اللي سرق الحساب وضاف بصمته بيطلع.
//   - قفل "محاولات كلمة سر غلط" ما بيمنع البصمة: توقيع الجهاز ما بينتخمّن.
// =====================================================================================

public sealed record PasskeyChallengeDto(string Challenge);
public sealed record PasskeyRegistrationOptionsDto(string Challenge, string UserHandle, string Username, string DisplayName, IReadOnlyList<string> ExistingCredentialIds);
public sealed record PasskeyDto(Guid Id, string CredentialId, string? DeviceName, DateTime CreatedAtUtc, DateTime? LastUsedAtUtc);

public sealed record BeginPasskeyRegistrationCommand(string Password);

public sealed record RegisterPasskeyCommand(
    string Challenge, string CredentialId, string PublicKey, int Algorithm, string ClientDataJson, string AuthenticatorData, string? DeviceName);

public sealed record PasskeyLoginCommand(
    string Challenge, string CredentialId, string ClientDataJson, string AuthenticatorData, string Signature, Guid? BranchId,
    string? IpAddress, string? DeviceInfo);

public sealed class PasskeyHandler
{
    private const int MaxPerUser = 10;

    private readonly IApplicationDbContext _context;
    private readonly IPasskeyChallengeStore _challenges;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ChangePasswordHandler _passwords;
    private readonly LoginHandler _loginHandler;
    private readonly INotificationDispatcher _notificationDispatcher;

    public PasskeyHandler(
        IApplicationDbContext context, IPasskeyChallengeStore challenges, ICurrentUserContext currentUser, IDateTimeProvider dateTimeProvider,
        ChangePasswordHandler passwords, LoginHandler loginHandler, INotificationDispatcher notificationDispatcher)
    {
        _context = context;
        _challenges = challenges;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
        _passwords = passwords;
        _loginHandler = loginHandler;
        _notificationDispatcher = notificationDispatcher;
    }

    private static Error Rejected() => Error.Forbidden("Passkey.Rejected", "ما زبط الدخول بالبصمة. ادخل بكلمة السر.");

    public PasskeyChallengeDto BeginLogin() => new(_challenges.Create(userId: null));

    public async Task<Result<PasskeyRegistrationOptionsDto>> BeginRegistrationAsync(
        BeginPasskeyRegistrationCommand command, CancellationToken cancellationToken)
    {
        var confirmed = await _passwords.ConfirmCurrentPasswordAsync(command.Password, cancellationToken);
        if (confirmed.IsFailure)
        {
            return Result.Failure<PasskeyRegistrationOptionsDto>(confirmed.Error!);
        }

        var user = confirmed.Value;
        var existing = await _context.UserPasskeys.AsNoTracking()
            .Where(p => p.UserId == user.Id).Select(p => p.CredentialId).ToListAsync(cancellationToken);
        return existing.Count >= MaxPerUser
            ? Result.Failure<PasskeyRegistrationOptionsDto>(Error.BusinessRule(
                "Passkey.TooMany", $"في {MaxPerUser} أجهزة مفعّلة على حسابك - احذف جهاز قديم أول."))
            : Result.Success(new PasskeyRegistrationOptionsDto(
                _challenges.Create(user.Id), global::System.Buffers.Text.Base64Url.EncodeToString(user.Id.ToByteArray()),
                user.Username, user.FullName, existing));
    }

    public async Task<Result<PasskeyDto>> RegisterAsync(
        RegisterPasskeyCommand command, IReadOnlyCollection<string> allowedOrigins, CancellationToken cancellationToken)
    {
        var invalid = Error.Validation("Passkey.RegistrationInvalid", "ما زبط تفعيل البصمة. جرّب مرة تانية.");
        var credentialId = PasskeyVerifier.Decode(command.CredentialId);
        var publicKey = PasskeyVerifier.Decode(command.PublicKey);
        var clientData = PasskeyVerifier.Decode(command.ClientDataJson);
        var authenticatorData = PasskeyVerifier.Decode(command.AuthenticatorData);
        if (_currentUser.UserId is not { } userId || credentialId is null || publicKey is null || clientData is null || authenticatorData is null
            || command.CredentialId.Length > UserPasskey.MaxCredentialIdLength || publicKey.Length > UserPasskey.MaxPublicKeyLength
            || !_challenges.TryConsume(command.Challenge ?? "", userId)
            || PasskeyVerifier.MatchClientData(clientData, "webauthn.create", command.Challenge!, allowedOrigins) is not { } rpId
            || !PasskeyVerifier.TryReadAuthenticatorData(authenticatorData, rpId, out var signCount)
            || !PasskeyVerifier.HasCredential(authenticatorData, credentialId)
            || !PasskeyVerifier.IsSupportedKey(publicKey, command.Algorithm))
        {
            return Result.Failure<PasskeyDto>(invalid);
        }

        if (await _context.UserPasskeys.AsNoTracking().AnyAsync(p => p.CredentialId == command.CredentialId, cancellationToken))
        {
            return Result.Failure<PasskeyDto>(Error.Conflict("Passkey.AlreadyRegistered", "هالجهاز مفعّل من قبل."));
        }

        var passkey = new UserPasskey(
            userId, command.CredentialId, publicKey, command.Algorithm, rpId, signCount, command.DeviceName, _dateTimeProvider.UtcNow);
        _context.UserPasskeys.Add(passkey);
        await _context.SaveChangesAsync(cancellationToken);

        var name = await AlertText.UserNameAsync(_context, userId, cancellationToken);
        await _notificationDispatcher.NotifyAsync(
            $"تفعيل دخول بالبصمة — {name}",
            $"{name} فعّل الدخول بالبصمة على جهاز: {passkey.DeviceName ?? "غير معروف"}.\nإذا مش هو، غيّر كلمة سر الحساب - بتنمسح كل بصماته.",
            cancellationToken, NotificationSeverity.Warning, link: "/users");

        return Result.Success(ToDto(passkey));
    }

    public async Task<Result<LoginResponse>> LoginAsync(
        PasskeyLoginCommand command, IReadOnlyCollection<string> allowedOrigins, CancellationToken cancellationToken)
    {
        var clientData = PasskeyVerifier.Decode(command.ClientDataJson);
        var authenticatorData = PasskeyVerifier.Decode(command.AuthenticatorData);
        var signature = PasskeyVerifier.Decode(command.Signature);
        if (clientData is null || authenticatorData is null || signature is null || string.IsNullOrEmpty(command.CredentialId)
            || !_challenges.TryConsume(command.Challenge ?? "", userId: null)
            || PasskeyVerifier.MatchClientData(clientData, "webauthn.get", command.Challenge!, allowedOrigins) is not { } rpId)
        {
            return Result.Failure<LoginResponse>(Rejected());
        }

        var passkey = await _context.UserPasskeys.FirstOrDefaultAsync(p => p.CredentialId == command.CredentialId, cancellationToken);
        // PostgreSQL وSQL Server بيقارنوا بلا تفريق أحرف كبيرة/صغيرة، ومعرّف المفتاح بيفرّق.
        if (passkey is null || !string.Equals(passkey.CredentialId, command.CredentialId, StringComparison.Ordinal) || passkey.RpId != rpId
            || !PasskeyVerifier.TryReadAuthenticatorData(authenticatorData, rpId, out var signCount)
            || !PasskeyVerifier.VerifySignature(passkey.PublicKey, passkey.Algorithm, authenticatorData, clientData, signature)
            || !passkey.TryRegisterUse(signCount, _dateTimeProvider.UtcNow))
        {
            return Result.Failure<LoginResponse>(Rejected());
        }

        var user = await _context.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == passkey.UserId, cancellationToken);
        if (user is null || !user.IsActive || user.IsDeleted)
        {
            return Result.Failure<LoginResponse>(Rejected());
        }

        return await _loginHandler.IssueSessionAsync(
            user,
            new LoginCommand(user.Username, "", ClientAppType.Admin, command.BranchId, command.IpAddress, command.DeviceInfo),
            _dateTimeProvider.UtcNow, cancellationToken);
    }

    public async Task<IReadOnlyList<PasskeyDto>> ListMineAsync(CancellationToken cancellationToken) =>
        (await _context.UserPasskeys.AsNoTracking()
            .Where(p => p.UserId == _currentUser.UserId)
            .OrderByDescending(p => p.CreatedAtUtc)
            .ToListAsync(cancellationToken)).Select(ToDto).ToList();

    public async Task<Result> DeleteMineAsync(Guid passkeyId, CancellationToken cancellationToken)
    {
        var deleted = await _context.UserPasskeys
            .Where(p => p.Id == passkeyId && p.UserId == _currentUser.UserId)
            .ExecuteDeleteAsync(cancellationToken);
        return deleted > 0 ? Result.Success() : Result.Failure(Error.NotFound("Passkey.NotFound", "الجهاز مش موجود."));
    }

    private static PasskeyDto ToDto(UserPasskey p) => new(p.Id, p.CredentialId, p.DeviceName, p.CreatedAtUtc, p.LastUsedAtUtc);
}
