using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Authentication.Login;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.CashManagement;
using SupermarketSystem.Domain.Identity;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Domain.Partners;

namespace SupermarketSystem.Application.Partners;

// =====================================================================================
// سحوبات الشركاء + "مستحق لصاحب المحل".
//   - من الصندوق: CashDrawerLog PayOut - بينقص المتوقع بتقفيل الصندوق.
//   - من جيبي: بلا أثر على الصندوق، وبينسجّل تلقائيًا نفس المبلغ كمستحق للي دفع (المستخدم الحالي).
//   - من الكاشير: الشريك بيكتب يوزره وكلمة سره (حتى لو الكاشير داخل بحسابه) - محاولات فاشلة بتنعدّ بنفس قفل
//     الدخول (UserLoginLog)، فما في تخمين كلمات سر من شاشة الكاشير.
// كل سحب بيوصل كتنبيه "مهم".
// =====================================================================================

public sealed record RecordPartnerWithdrawalCommand(
    Guid PartnerId, decimal Amount, PartnerWithdrawalSource Source, string? Notes, DateTime? OccurredAtUtc, Guid ClientRequestId);

/// <summary>
/// طريقة تحقق وحدة بس: يوزر+كلمة سر (دايمًا)، أو OtpChallengeId+OtpCode (كود تلغرام)، أو Barcode (باركود الشريك) -
/// الطريقتين الأخيرتين لازم يكونوا مفعّلين من الإعدادات (PartnerVerificationSettingsKeys).
/// </summary>
public sealed record RecordVerifiedPartnerWithdrawalCommand(
    Guid BranchId, string? Username, string? Password, decimal Amount, string? Notes, Guid ClientRequestId,
    Guid? OtpChallengeId = null, string? OtpCode = null, string? Barcode = null);

public sealed record PartnerWithdrawalResponse(
    Guid WithdrawalId, Guid PartnerId, string PartnerName, decimal Amount, int SourceCode, string SourceTitle, decimal NewBalance, bool WasReplay);

public sealed record PartnerWithdrawalDto(
    Guid Id, Guid PartnerId, string PartnerName, decimal Amount, int SourceCode, string SourceTitle, DateTime OccurredAtUtc,
    string? Notes, string RecordedByName, string? PaidByName, bool RecordedAtCashier,
    // سحب فوق رصيد الشريك (28/10/2026): الرصيد قبل السحب + علامة مراجعة ومين راجعها.
    decimal? BalanceBefore = null, bool NeedsReview = false, string? ReviewedByName = null, DateTime? ReviewedAtUtc = null);

public sealed record GetPartnerWithdrawalsQuery(Guid? BranchId, Guid? PartnerId);

internal sealed class PartnerWithdrawalRecorder
{
    private readonly IApplicationDbContext _context;
    private readonly INotificationDispatcher _notificationDispatcher;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ITransactionalExecutor _transactionalExecutor;
    private readonly IPartnerLock _partnerLock;

    public PartnerWithdrawalRecorder(
        IApplicationDbContext context, INotificationDispatcher notificationDispatcher, IDateTimeProvider dateTimeProvider,
        ITransactionalExecutor transactionalExecutor, IPartnerLock partnerLock)
    {
        _context = context;
        _notificationDispatcher = notificationDispatcher;
        _dateTimeProvider = dateTimeProvider;
        _transactionalExecutor = transactionalExecutor;
        _partnerLock = partnerLock;
    }

    public async Task<Result<PartnerWithdrawalResponse>> RecordAsync(
        Partner partner, decimal amount, PartnerWithdrawalSource source, string? notes, DateTime? occurredAtUtc,
        Guid clientRequestId, Guid actorUserId, bool atCashier, CancellationToken cancellationToken, string? cashierVerification = null)
    {
        var replay = await _context.PartnerWithdrawals.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(w => w.ClientRequestId == clientRequestId, cancellationToken);
        if (replay is not null)
        {
            var replayBalance = await BalanceAsync(partner, cancellationToken);
            return Result.Success(new PartnerWithdrawalResponse(
                replay.Id, partner.Id, partner.FullName, replay.Amount, (int)replay.Source, PartnerTitles.Source(replay.Source), replayBalance, WasReplay: true));
        }

        amount = MoneyInputPolicy.Round(amount);
        if (amount <= 0)
        {
            return Result.Failure<PartnerWithdrawalResponse>(Error.Validation("PartnerWithdrawal.AmountInvalid", "المبلغ لازم يكون أكبر من صفر."));
        }

        if (!Enum.IsDefined(source))
        {
            return Result.Failure<PartnerWithdrawalResponse>(Error.Validation("PartnerWithdrawal.SourceInvalid", "مصدر السحب مش صحيح."));
        }

        if (notes is { Length: > PartnerWithdrawal.MaxNotesLength })
        {
            return Result.Failure<PartnerWithdrawalResponse>(Error.Validation("PartnerWithdrawal.NotesTooLong", "الملاحظة طويلة كتير."));
        }

        if (!partner.IsActive)
        {
            return Result.Failure<PartnerWithdrawalResponse>(Error.BusinessRule("PartnerWithdrawal.PartnerInactive", "الشريك موقوف."));
        }

        var now = _dateTimeProvider.UtcNow;
        var at = occurredAtUtc is { } requested && requested <= now ? DateTime.SpecifyKind(requested, DateTimeKind.Utc) : now;
        if (!MoneyInputPolicy.IsPlausiblePastDate(at, now))
        {
            return Result.Failure<PartnerWithdrawalResponse>(Error.Validation("PartnerWithdrawal.DateInvalid", "تاريخ السحب مش صحيح."));
        }

        // سقف السحب (28/10/2026، ثغرة #3): الرصيد قبل السحب بينحسب **تحت قفل الشريك جوّا معاملة** (الرصيد محسوب مش مخزَّن) - سحبين متزامنين
        // ما بيقرأوا نفس الرصيد. السحب فوق الرصيد ما بينمنع (§1.6 - ممكن سلفة متفق عليها، والرصيد ممكن يصير سالب)، بس بيتعلّم NeedsReview
        // وبيطلع تنبيه خطير بدل "مهم".
        var saved = await _transactionalExecutor.ExecuteAsync<PartnerWithdrawal>(async ct =>
        {
            await _partnerLock.LockAsync(partner.Id, ct);
            var balanceBefore = await BalanceAsync(partner, ct);

            var withdrawal = new PartnerWithdrawal(
                partner.BranchId, partner.Id, amount, source, at, notes, actorUserId,
                source == PartnerWithdrawalSource.OwnerPocket ? actorUserId : null, atCashier, clientRequestId);
            withdrawal.RecordBalanceBefore(balanceBefore);
            _context.PartnerWithdrawals.Add(withdrawal);

            if (source == PartnerWithdrawalSource.Drawer)
            {
                // وقت التسجيل (مش تاريخ السحب المكتوب): التقفيل بيجمع حركات الصندوق بعد آخر تقفيل، فسحب مؤرَّخ قبله كان بيضيع من
                // "المتوقع" ويطلع عجز وهمي بالتقفيل الجاي (انمسك بمراجعة الكود 13/11/2026). تاريخ السحب بيضل على السحب نفسه.
                _context.CashDrawerLogs.Add(new CashDrawerLog(
                    partner.BranchId, CashDrawerMovementType.PayOut, amount, CashDrawerReferenceType.PartnerWithdrawal, withdrawal.Id, actorUserId, now));
            }
            else
            {
                _context.OwnerReceivableEntries.Add(OwnerReceivableEntry.ForPocketWithdrawal(withdrawal));
            }

            await _context.SaveChangesAsync(ct);
            return Result.Success(withdrawal);
        }, cancellationToken);

        if (saved.IsFailure)
        {
            return Result.Failure<PartnerWithdrawalResponse>(saved.Error!);
        }

        var withdrawal = saved.Value;
        var balance = await BalanceAsync(partner, cancellationToken);
        var who = await AlertText.UserNameAsync(_context, actorUserId, cancellationToken);
        var branch = await AlertText.BranchNameAsync(_context, partner.BranchId, cancellationToken);
        var overBalance = withdrawal.NeedsReview;
        await _notificationDispatcher.NotifyAsync(
            (overBalance ? "سحب شريك فوق رصيده — " : "سحب شريك — ") + $"{partner.FullName} ({amount:0.000} د.أ)",
            $"{partner.FullName} سحب {amount:0.000} د.أ {PartnerTitles.Source(source)} بفرع {branch}" +
            (atCashier ? $" - من الكاشير (سجّله {who} وتحقق {cashierVerification ?? "بحساب الشريك"})" : $" - سجّله {who}") +
            (overBalance ? $".\nرصيده قبل السحب كان {withdrawal.BalanceBefore:0.000} د.أ بس — السحب أكبر منه بـ{amount - withdrawal.BalanceBefore:0.000} د.أ (بانتظار مراجعتك من صفحة الشركاء)." : "") +
            $"\nرصيده بعد السحب: {balance:0.000} د.أ" + (notes is null ? "" : $"\nملاحظة: {notes}") +
            (source == PartnerWithdrawalSource.OwnerPocket ? $"\nانسجّل {amount:0.000} د.أ مستحق لـ{who}." : ""),
            cancellationToken,
            overBalance ? NotificationSeverity.Critical : NotificationSeverity.Warning,
            link: "/partners?tab=withdrawals");

        return Result.Success(new PartnerWithdrawalResponse(
            withdrawal.Id, partner.Id, partner.FullName, amount, (int)source, PartnerTitles.Source(source), balance, WasReplay: false));
    }

    private async Task<decimal> BalanceAsync(Partner partner, CancellationToken cancellationToken)
    {
        var balances = await PartnerLedger.LoadBalancesAsync(_context, new[] { (partner.Id, partner.BranchId, partner.UserId) }, cancellationToken);
        return balances[partner.Id].Current;
    }
}

public sealed class RecordPartnerWithdrawalHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly PartnerWithdrawalRecorder _recorder;

    public RecordPartnerWithdrawalHandler(
        IApplicationDbContext context, ICurrentUserContext currentUser, INotificationDispatcher notificationDispatcher, IDateTimeProvider dateTimeProvider,
        ITransactionalExecutor transactionalExecutor, IPartnerLock partnerLock)
    {
        _context = context;
        _currentUser = currentUser;
        _recorder = new PartnerWithdrawalRecorder(context, notificationDispatcher, dateTimeProvider, transactionalExecutor, partnerLock);
    }

    public async Task<Result<PartnerWithdrawalResponse>> HandleAsync(RecordPartnerWithdrawalCommand command, CancellationToken cancellationToken)
    {
        if (command.ClientRequestId == Guid.Empty)
        {
            return Result.Failure<PartnerWithdrawalResponse>(Error.Validation("PartnerWithdrawal.ClientRequestIdRequired", "رقم الطلب ناقص. حدّث الصفحة وجرّب مرة تانية."));
        }

        var partner = await _context.Partners.AsNoTracking().FirstOrDefaultAsync(p => p.Id == command.PartnerId, cancellationToken);
        if (partner is null)
        {
            return Result.Failure<PartnerWithdrawalResponse>(Error.NotFound("Partner.NotFound", "الشريك مش موجود."));
        }

        var actor = _currentUser.UserId ?? throw new InvalidOperationException("لا يمكن تسجيل سحب بلا هوية مستخدم.");
        return await _recorder.RecordAsync(partner, command.Amount, command.Source, command.Notes, command.OccurredAtUtc,
            command.ClientRequestId, actor, atCashier: false, cancellationToken);
    }
}

/// <summary>سحب الشريك من شاشة الكاشير: يوزره وكلمة سره بيثبتوا إنه هو (الكاشير داخل بحسابه هو)، والسحب من الصندوق.</summary>
public sealed class RecordVerifiedPartnerWithdrawalHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ISettingsProvider _settingsProvider;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly PartnerWithdrawalRecorder _recorder;
    private readonly ITransactionalExecutor _transactionalExecutor;
    private readonly IPartnerLock _partnerLock;
    private readonly INotificationDispatcher _notificationDispatcher;

    private static Error InvalidCredentials() =>
        Error.Forbidden("PartnerWithdrawal.InvalidCredentials", "اسم المستخدم أو كلمة السر غير صحيحة.");

    public RecordVerifiedPartnerWithdrawalHandler(
        IApplicationDbContext context, ICurrentUserContext currentUser, IPasswordHasher passwordHasher,
        ISettingsProvider settingsProvider, INotificationDispatcher notificationDispatcher, IDateTimeProvider dateTimeProvider,
        ITransactionalExecutor transactionalExecutor, IPartnerLock partnerLock)
    {
        _notificationDispatcher = notificationDispatcher;
        _context = context;
        _currentUser = currentUser;
        _passwordHasher = passwordHasher;
        _settingsProvider = settingsProvider;
        _dateTimeProvider = dateTimeProvider;
        _transactionalExecutor = transactionalExecutor;
        _partnerLock = partnerLock;
        _recorder = new PartnerWithdrawalRecorder(context, notificationDispatcher, dateTimeProvider, transactionalExecutor, partnerLock);
    }

    public async Task<Result<PartnerWithdrawalResponse>> HandleAsync(RecordVerifiedPartnerWithdrawalCommand command, CancellationToken cancellationToken)
    {
        if (command.ClientRequestId == Guid.Empty)
        {
            return Result.Failure<PartnerWithdrawalResponse>(InvalidCredentials());
        }

        if (!_currentUser.IsCrossBranchAccessAllowed && _currentUser.BranchId != command.BranchId)
        {
            return Result.Failure<PartnerWithdrawalResponse>(Error.Forbidden("PartnerWithdrawal.BranchNotAllowed", "مش فرعك."));
        }

        if (!string.IsNullOrWhiteSpace(command.Barcode))
        {
            return await HandleBarcodeAsync(command, cancellationToken);
        }

        if (command.OtpChallengeId is not null)
        {
            return await HandleOtpAsync(command, cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(command.Username) || string.IsNullOrWhiteSpace(command.Password))
        {
            return Result.Failure<PartnerWithdrawalResponse>(InvalidCredentials());
        }

        var now = _dateTimeProvider.UtcNow;
        var user = await _context.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Username == command.Username!.Trim(), cancellationToken);
        if (user is null || string.IsNullOrWhiteSpace(user.PasswordHash) || !user.IsActive || user.IsDeleted)
        {
            return Result.Failure<PartnerWithdrawalResponse>(InvalidCredentials());
        }

        if (await IsLockedOutAsync(user.Id, now, cancellationToken))
        {
            return Result.Failure<PartnerWithdrawalResponse>(Error.Forbidden(
                "Auth.AccountLocked", "حساب الشريك مقفل مؤقتًا بسبب محاولات فاشلة متكررة - جرّب بعدين."));
        }

        if (_passwordHasher.Verify(command.Password, user.PasswordHash) == PasswordVerificationOutcome.Failed)
        {
            _context.UserLoginLogs.Add(new UserLoginLog(user.Id, command.BranchId, now, false, _currentUser.IpAddress));
            await _context.SaveChangesAsync(cancellationToken);
            // هالمحاولة هي اللي قفلته: حدا واقف عالكاشير بيخمّن كلمة سر الشريك ليسحب مصاري. كان بينقفل بصمت.
            if (await IsLockedOutAsync(user.Id, now, cancellationToken))
            {
                var cashier = await AlertText.UserNameAsync(_context, _currentUser.UserId, cancellationToken);
                await _notificationDispatcher.NotifyAsync(
                    $"محاولات سحب باسم {user.FullName} بكلمة سر غلط",
                    $"من الكاشير الداخل بحساب: {cashier}\nالمبلغ بآخر محاولة: {command.Amount:0.000}\nالحساب انقفل مؤقتًا. إذا مش الشريك نفسه، راجع الكاميرا وغيّر كلمة السر.",
                    cancellationToken, NotificationSeverity.Critical, link: "/sessions");
            }

            return Result.Failure<PartnerWithdrawalResponse>(InvalidCredentials());
        }

        var partner = await _context.Partners.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(p => p.BranchId == command.BranchId && p.UserId == user.Id && p.IsActive, cancellationToken);
        if (partner is null)
        {
            return Result.Failure<PartnerWithdrawalResponse>(Error.Forbidden(
                "PartnerWithdrawal.NotAPartner", "هالحساب مش مربوط بشريك بهالفرع - الربط من صفحة الشركاء بلوحة الإدارة."));
        }

        var actor = _currentUser.UserId ?? user.Id;
        return await _recorder.RecordAsync(partner, command.Amount, PartnerWithdrawalSource.Drawer, command.Notes, null,
            command.ClientRequestId, actor, atCashier: true, cancellationToken, "بيوزر وكلمة سر الشريك");
    }

    /// <summary>باركود الشريك الشخصي (مطبوع بكرت) - hash بس بالقاعدة.</summary>
    private async Task<Result<PartnerWithdrawalResponse>> HandleBarcodeAsync(RecordVerifiedPartnerWithdrawalCommand command, CancellationToken cancellationToken)
    {
        if (!await _settingsProvider.GetBoolAsync(PartnerVerificationSettingsKeys.BarcodeEnabled, false, cancellationToken))
        {
            return Result.Failure<PartnerWithdrawalResponse>(Error.Forbidden(
                "PartnerWithdrawal.BarcodeDisabled", "التحقق بباركود الشريك مش مفعّل - بيتفعّل من صفحة الإعدادات."));
        }

        if (PartnerVerificationSecrets.NormalizeBarcode(command.Barcode) is not { } barcode)
        {
            return Result.Failure<PartnerWithdrawalResponse>(InvalidBarcode());
        }

        var hash = PartnerVerificationSecrets.Hash(barcode);
        var partner = await _context.Partners.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(p => p.BranchId == command.BranchId && p.IsActive && p.CashierBarcodeHash == hash, cancellationToken);
        if (partner is null)
        {
            return Result.Failure<PartnerWithdrawalResponse>(InvalidBarcode());
        }

        var actor = _currentUser.UserId ?? throw new InvalidOperationException("لا يمكن تسجيل سحب بلا هوية مستخدم.");
        return await _recorder.RecordAsync(partner, command.Amount, PartnerWithdrawalSource.Drawer, command.Notes, null,
            command.ClientRequestId, actor, atCashier: true, cancellationToken, "بباركود الشريك الشخصي");
    }

    /// <summary>كود تلغرام: نفس الشريك، نفس الفرع، نفس المبلغ، لسا صالح - وإعادة إرسال نفس السحب (نفس ClientRequestId) بتنقبل.</summary>
    private async Task<Result<PartnerWithdrawalResponse>> HandleOtpAsync(RecordVerifiedPartnerWithdrawalCommand command, CancellationToken cancellationToken)
    {
        if (!await _settingsProvider.GetBoolAsync(PartnerVerificationSettingsKeys.TelegramOtpEnabled, false, cancellationToken))
        {
            return Result.Failure<PartnerWithdrawalResponse>(Error.Forbidden(
                "PartnerOtp.Disabled", "التحقق بكود تلغرام مش مفعّل - بيتفعّل من صفحة الإعدادات."));
        }

        var challenge = await _context.PartnerOtpChallenges.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == command.OtpChallengeId && c.BranchId == command.BranchId, cancellationToken);
        if (challenge is null)
        {
            return Result.Failure<PartnerWithdrawalResponse>(InvalidOtp());
        }

        var partner = await _context.Partners.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == challenge.PartnerId && p.IsActive, cancellationToken);
        if (partner is null)
        {
            return Result.Failure<PartnerWithdrawalResponse>(InvalidOtp());
        }

        var actor = _currentUser.UserId ?? throw new InvalidOperationException("لا يمكن تسجيل سحب بلا هوية مستخدم.");
        if (challenge.ConsumedByClientRequestId == command.ClientRequestId)
        {
            // نفس السحب انبعت مرة تانية (انقطاع نت بعد ما انسجّل) - الـrecorder بيرجّع نفس النتيجة.
            return await _recorder.RecordAsync(partner, challenge.Amount, PartnerWithdrawalSource.Drawer, command.Notes, null,
                command.ClientRequestId, actor, atCashier: true, cancellationToken, "بكود تلغرام");
        }

        // الفحص والحرق تحت قفل الشريك وبقراءة جديدة: طلبين متزامنين بنفس الكود كانوا ينقبلوا الاتنين، والتخمين المتزامن كان يتجاوز
        // حد المحاولات. الرفض بيرجع كقيمة (مش Failure) عشان عدّاد المحاولات الغلط ينحفظ وما يتراجع مع المعاملة.
        var amount = Math.Round(command.Amount, 3, MidpointRounding.AwayFromZero);
        var consumed = await _transactionalExecutor.ExecuteAsync<OtpDecision>(async ct =>
        {
            await _partnerLock.LockAsync(partner.Id, ct);
            var locked = await _context.PartnerOtpChallenges.FirstAsync(c => c.Id == challenge.Id, ct);
            if (locked.ConsumedByClientRequestId == command.ClientRequestId)
            {
                return Result.Success(new OtpDecision(null));
            }

            var now = _dateTimeProvider.UtcNow;
            if (!locked.IsUsable(now))
            {
                return Result.Success(new OtpDecision(Error.Forbidden(
                    "PartnerOtp.Expired", "الكود خلص أو انستعمل أو انحرق بمحاولات غلط - اطلب كود جديد.")));
            }

            if (string.IsNullOrWhiteSpace(command.OtpCode) || !PartnerVerificationSecrets.HashEquals(command.OtpCode.Trim(), locked.CodeHash))
            {
                locked.RegisterFailedAttempt();
                await _context.SaveChangesAsync(ct);
                return Result.Success(new OtpDecision(InvalidOtp()));
            }

            if (amount != locked.Amount)
            {
                return Result.Success(new OtpDecision(Error.Forbidden(
                    "PartnerOtp.AmountMismatch", $"الكود انطلب لسحب {locked.Amount:0.000} د.أ بس - لمبلغ تاني اطلب كود جديد.")));
            }

            locked.Consume(now, command.ClientRequestId);
            await _context.SaveChangesAsync(ct);
            return Result.Success(new OtpDecision(null));
        }, cancellationToken);

        if ((consumed.IsFailure ? consumed.Error : consumed.Value.Rejection) is { } rejection)
        {
            return Result.Failure<PartnerWithdrawalResponse>(rejection);
        }

        return await _recorder.RecordAsync(partner, challenge.Amount, PartnerWithdrawalSource.Drawer, command.Notes, null,
            command.ClientRequestId, actor, atCashier: true, cancellationToken, "بكود تلغرام");
    }

    private sealed record OtpDecision(Error? Rejection);

    private static Error InvalidBarcode() =>
        Error.Forbidden("PartnerWithdrawal.InvalidBarcode", "الباركود مش معروف أو انلغى - اطلب كرت جديد من صفحة الشركاء.");

    private static Error InvalidOtp() =>
        Error.Forbidden("PartnerOtp.Invalid", "الكود غلط.");

    /// <summary>نفس قاعدة قفل الدخول (LoginHandler): آخر N محاولات كلها فاشلة وآخرها ضمن مدة القفل.</summary>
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

        if (recent.Count < maxAttempts || recent.Any(a => a.Success))
        {
            return false;
        }

        var lockoutMinutes = await _settingsProvider.GetDecimalAsync(AuthSettingsKeys.LockoutDurationMinutes, 15m, cancellationToken);
        return utcNow < recent[0].AttemptedAtUtc.AddMinutes((double)lockoutMinutes);
    }
}

public sealed class GetPartnerWithdrawalsHandler
{
    private readonly IApplicationDbContext _context;

    public GetPartnerWithdrawalsHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<PartnerWithdrawalDto>> HandleAsync(GetPartnerWithdrawalsQuery query, CancellationToken cancellationToken)
    {
        var withdrawals = _context.PartnerWithdrawals.AsNoTracking();
        if (query.BranchId is { } branchId)
        {
            withdrawals = withdrawals.Where(w => w.BranchId == branchId);
        }

        if (query.PartnerId is { } partnerId)
        {
            withdrawals = withdrawals.Where(w => w.PartnerId == partnerId);
        }

        var rows = await withdrawals.OrderByDescending(w => w.OccurredAtUtc).Take(300).ToListAsync(cancellationToken);

        var partnerIds = rows.Select(r => r.PartnerId).Distinct().ToList();
        var partnerNames = await _context.Partners.IgnoreQueryFilters().AsNoTracking()
            .Where(p => partnerIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.FullName, cancellationToken);
        var userIds = rows.Select(r => r.RecordedByUserId)
            .Concat(rows.Where(r => r.PaidByUserId != null).Select(r => r.PaidByUserId!.Value))
            .Concat(rows.Where(r => r.ReviewedByUserId != null).Select(r => r.ReviewedByUserId!.Value))
            .Distinct().ToList();
        var userNames = await _context.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);

        return rows.Select(r => new PartnerWithdrawalDto(
            r.Id, r.PartnerId, partnerNames.GetValueOrDefault(r.PartnerId, ""), r.Amount, (int)r.Source, PartnerTitles.Source(r.Source),
            r.OccurredAtUtc, r.Notes, userNames.GetValueOrDefault(r.RecordedByUserId, ""),
            r.PaidByUserId is { } paid ? userNames.GetValueOrDefault(paid) : null, r.RecordedAtCashier,
            r.BalanceBefore, r.NeedsReview, r.ReviewedByUserId is { } reviewer ? userNames.GetValueOrDefault(reviewer) : null, r.ReviewedAtUtc)).ToList();
    }
}

/// <summary>
/// "تمت المراجعة" لسحب شريك فوق رصيده (28/10/2026). صاحب المحل (Partners.Manage) بس. سحب مش بحاجة مراجعة = 422، ومراجَع قبل = نجاح بلا
/// تغيير (ما بنكتب فوق أول مراجع).
/// </summary>
public sealed class MarkPartnerWithdrawalReviewedHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;

    public MarkPartnerWithdrawalReviewedHandler(IApplicationDbContext context, ICurrentUserContext currentUser, IDateTimeProvider dateTimeProvider)
    {
        _context = context;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
    }

    public async Task<Result> HandleAsync(Guid withdrawalId, CancellationToken cancellationToken)
    {
        var withdrawal = await _context.PartnerWithdrawals.FirstOrDefaultAsync(w => w.Id == withdrawalId, cancellationToken);
        if (withdrawal is null)
        {
            return Result.Failure(Error.NotFound("PartnerWithdrawal.NotFound", "السحب مش موجود."));
        }

        if (!withdrawal.NeedsReview)
        {
            return Result.Failure(Error.BusinessRule("PartnerWithdrawal.NoReviewNeeded", "هالسحب ضمن رصيد الشريك - ما بحاجة مراجعة."));
        }

        var actor = _currentUser.UserId ?? throw new InvalidOperationException("لا يمكن المراجعة بلا هوية مستخدم.");
        if (withdrawal.MarkReviewed(actor, _dateTimeProvider.UtcNow))
        {
            await _context.SaveChangesAsync(cancellationToken);
        }

        return Result.Success();
    }
}

// ===== مستحق لصاحب المحل =====

public sealed record OwnerReceivableEntryDto(
    Guid Id, int TypeCode, string TypeTitle, decimal Amount, DateTime OccurredAtUtc, string? SourceTitle, string? Notes);

public sealed record OwnerReceivableDto(
    Guid BranchId, string BranchName, Guid OwnerUserId, string OwnerName, decimal Balance, IReadOnlyList<OwnerReceivableEntryDto> Entries);

public sealed record GetOwnerReceivablesQuery(Guid? BranchId);

public sealed record RecordOwnerRepaymentCommand(
    Guid BranchId, Guid OwnerUserId, decimal Amount, OwnerRepaymentSource Source, string? Notes, Guid ClientRequestId);

public sealed class GetOwnerReceivablesHandler
{
    private readonly IApplicationDbContext _context;

    public GetOwnerReceivablesHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<OwnerReceivableDto>> HandleAsync(GetOwnerReceivablesQuery query, CancellationToken cancellationToken)
    {
        var entries = _context.OwnerReceivableEntries.AsNoTracking();
        if (query.BranchId is { } branchId)
        {
            entries = entries.Where(e => e.BranchId == branchId);
        }

        var rows = await entries.OrderByDescending(e => e.OccurredAtUtc).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return Array.Empty<OwnerReceivableDto>();
        }

        var ownerIds = rows.Select(r => r.OwnerUserId).Distinct().ToList();
        var ownerNames = await _context.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => ownerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
        var branchIds = rows.Select(r => r.BranchId).Distinct().ToList();
        var branchNames = await _context.Branches.AsNoTracking()
            .Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);

        return rows.GroupBy(r => (r.BranchId, r.OwnerUserId))
            .Select(g => new OwnerReceivableDto(
                g.Key.BranchId, branchNames.GetValueOrDefault(g.Key.BranchId, ""), g.Key.OwnerUserId, ownerNames.GetValueOrDefault(g.Key.OwnerUserId, ""),
                g.Sum(e => e.Type == OwnerReceivableEntryType.PaidPartnerFromPocket ? e.Amount : -e.Amount),
                g.Select(e => new OwnerReceivableEntryDto(
                    e.Id, (int)e.Type,
                    e.Type == OwnerReceivableEntryType.PaidPartnerFromPocket ? "دفع لشريك من جيبه" : "استرجاع",
                    e.Amount, e.OccurredAtUtc,
                    e.RepaymentSource switch { OwnerRepaymentSource.Drawer => "من الصندوق", OwnerRepaymentSource.Outside => "برّا الصندوق", _ => null },
                    e.Notes)).ToList()))
            .OrderByDescending(d => d.Balance)
            .ToList();
    }
}

/// <summary>صاحب المحل استرجع مستحقه (فعل يدوي صريح - لا استرجاع تلقائي). ما بيقدر يسترجع أكتر من المستحق.</summary>
public sealed class RecordOwnerRepaymentHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly INotificationDispatcher _notificationDispatcher;
    private readonly ITransactionalExecutor _transactionalExecutor;

    public RecordOwnerRepaymentHandler(
        IApplicationDbContext context, ICurrentUserContext currentUser, IDateTimeProvider dateTimeProvider, INotificationDispatcher notificationDispatcher,
        ITransactionalExecutor transactionalExecutor)
    {
        _transactionalExecutor = transactionalExecutor;
        _context = context;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
        _notificationDispatcher = notificationDispatcher;
    }

    public async Task<Result<decimal>> HandleAsync(RecordOwnerRepaymentCommand command, CancellationToken cancellationToken)
    {
        if (command.ClientRequestId == Guid.Empty)
        {
            return Result.Failure<decimal>(Error.Validation("OwnerRepayment.ClientRequestIdRequired", "رقم الطلب ناقص. حدّث الصفحة وجرّب مرة تانية."));
        }

        async Task<decimal> BalanceAsync() => await _context.OwnerReceivableEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.BranchId == command.BranchId && e.OwnerUserId == command.OwnerUserId)
            .SumAsync(e => e.Type == OwnerReceivableEntryType.PaidPartnerFromPocket ? e.Amount : -e.Amount, cancellationToken);

        if (await _context.OwnerReceivableEntries.IgnoreQueryFilters().AnyAsync(e => e.ClientRequestId == command.ClientRequestId, cancellationToken))
        {
            return Result.Success(await BalanceAsync());
        }

        var amount = MoneyInputPolicy.Round(command.Amount);
        if (amount <= 0 || !Enum.IsDefined(command.Source))
        {
            return Result.Failure<decimal>(Error.Validation("OwnerRepayment.Invalid", "المبلغ لازم يكون أكبر من صفر."));
        }

        if (!_currentUser.IsCrossBranchAccessAllowed && _currentUser.BranchId != command.BranchId)
        {
            return Result.Failure<decimal>(Error.Forbidden("OwnerRepayment.BranchNotAllowed", "مش فرعك."));
        }

        var actor = _currentUser.UserId ?? throw new InvalidOperationException("لا يمكن تسجيل استرجاع بلا هوية مستخدم.");
        var now = _dateTimeProvider.UtcNow;

        // المستحق محسوب مش مخزَّن: قفل صف صاحب المستحق لآخر المعاملة (تحديث بلا تغيير، §5.5)، وإلا استرجاعين سوا بيشوفوا نفس المستحق
        // وبيطلع من الصندوق أكتر منه (انمسك 23/12/2026: 6 طلبات متزامنة انقبلوا كلهم).
        var saved = await _transactionalExecutor.ExecuteAsync<decimal>(async ct =>
        {
            await _context.Users.IgnoreQueryFilters().Where(u => u.Id == command.OwnerUserId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, u => u.IsActive), ct);

            var current = await BalanceAsync();
            if (amount > current)
            {
                return Result.Failure<decimal>(Error.BusinessRule(
                    "OwnerRepayment.ExceedsBalance", $"المستحق {current:0.000} د.أ بس - ما بينفع تسترجع أكتر منه."));
            }

            var entry = OwnerReceivableEntry.Repayment(command.BranchId, command.OwnerUserId, amount, now, command.Source, command.Notes, actor, command.ClientRequestId);
            _context.OwnerReceivableEntries.Add(entry);

            if (command.Source == OwnerRepaymentSource.Drawer)
            {
                _context.CashDrawerLogs.Add(new CashDrawerLog(
                    command.BranchId, CashDrawerMovementType.PayOut, amount, CashDrawerReferenceType.OwnerReceivableRepayment, entry.Id, actor, now));
            }

            await _context.SaveChangesAsync(ct);
            return Result.Success(current);
        }, cancellationToken);
        if (saved.IsFailure)
        {
            return saved;
        }

        var balance = saved.Value;
        var owner = await AlertText.UserNameAsync(_context, command.OwnerUserId, cancellationToken);
        await _notificationDispatcher.NotifyAsync(
            $"استرجاع مستحق — {owner} ({amount:0.000} د.أ)",
            $"{owner} استرجع {amount:0.000} د.أ من مستحقه ({(command.Source == OwnerRepaymentSource.Drawer ? "من الصندوق" : "برّا الصندوق")}). الباقي إله: {balance - amount:0.000} د.أ.",
            cancellationToken,
            NotificationSeverity.Warning,
            link: "/partners?tab=owner");

        return Result.Success(balance - amount);
    }
}
