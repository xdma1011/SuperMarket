using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.Customers;

namespace SupermarketSystem.Application.CustomerAuth.VerifyCustomerOtp;

public sealed record VerifyCustomerOtpCommand(string Phone, string Code);

public sealed record VerifyCustomerOtpResponse(string AccessToken, DateTime ExpiresAtUtc, Guid CustomerId);

/// <summary>
/// خطوة 2: يتحقق من الكود المُرسَل بـRequestCustomerOtpHandler، وعند
/// النجاح يجلب-أو-ينشئ Customer بنفس نمط PlaceOrderHandler بالضبط، ثم
/// يصدر توكن هوية (ICustomerAuthTokenService). آخر كود صالح غير
/// مستخدم لنفس الرقم فقط يُقبل - لا "أي كود سابق صالح لهالرقم".
/// </summary>
public sealed class VerifyCustomerOtpHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICustomerAuthTokenService _customerAuthTokenService;
    private readonly IDateTimeProvider _dateTimeProvider;

    public VerifyCustomerOtpHandler(
        IApplicationDbContext context,
        ICustomerAuthTokenService customerAuthTokenService,
        IDateTimeProvider dateTimeProvider)
    {
        _context = context;
        _customerAuthTokenService = customerAuthTokenService;
        _dateTimeProvider = dateTimeProvider;
    }

    public async Task<Result<VerifyCustomerOtpResponse>> HandleAsync(
        VerifyCustomerOtpCommand command, CancellationToken cancellationToken)
    {
        // حقل ناقص من الـJSON ({}) بيوصل null رغم الـnon-nullable - كان NRE (500) لحد ما كشفه الفز العنيف.
        var phone = CustomerAppPhone.Canonical(command.Phone) ?? string.Empty;
        var codeHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes((command.Code ?? string.Empty).Trim())));
        var now = _dateTimeProvider.UtcNow;

        var otpCode = await _context.CustomerOtpCodes.AsNoTracking()
            .Where(o => o.Phone == phone)
            .OrderByDescending(o => o.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        // المحاولة بتنحسب بجملة وحدة بالقاعدة *قبل* مقارنة الكود: مية تخمين بنفس اللحظة = 5 محاولات بس.
        if (otpCode is null || await UsableCode(otpCode.Id, now)
                .Where(o => o.Attempts < CustomerOtpCode.MaxAttempts)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Attempts, o => o.Attempts + 1), cancellationToken) == 0)
        {
            return InvalidCode();
        }

        // والكود بيشتغل مرة وحدة حتى لو طلبين صح وصلوا سوا.
        var hashesMatch = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(otpCode.CodeHash), Encoding.UTF8.GetBytes(codeHash));
        if (!hashesMatch || await UsableCode(otpCode.Id, now)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.IsUsed, true), cancellationToken) == 0)
        {
            return InvalidCode();
        }

        // نفس الشخص ممكن يكون انسجّل عند الكاشير بصيغة تانية لرقمه (962...) - نفس الزبون، مش زبون جديد بلا نقاطه ودينه.
        var storedForms = CustomerAppPhone.StoredForms(phone);
        var customers = await _context.Customers
            .Where(c => c.Phone != null && storedForms.Contains(c.Phone) && !c.IsDeleted)
            .OrderBy(c => c.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        if (customers.Any(c => c.IsBlocked))
        {
            return Result.Failure<VerifyCustomerOtpResponse>(
                Error.Forbidden("CustomerOtp.Blocked", "هذا الرقم محظور من استخدام تطبيق الطلبات."));
        }

        var customer = customers.FirstOrDefault(c => c.Phone == phone) ?? customers.FirstOrDefault();
        if (customer is null)
        {
            customer = new Customer(phone, phone, email: null);
            _context.Customers.Add(customer);
        }

        await _context.SaveChangesAsync(cancellationToken);

        var token = _customerAuthTokenService.CreateAccessToken(customer.Id, phone);
        return Result.Success(new VerifyCustomerOtpResponse(token.Token, token.ExpiresAtUtc, customer.Id));
    }

    private IQueryable<CustomerOtpCode> UsableCode(Guid id, DateTime now) =>
        _context.CustomerOtpCodes.Where(o => o.Id == id && !o.IsUsed && o.ExpiresAtUtc >= now);

    private static Result<VerifyCustomerOtpResponse> InvalidCode() => Result.Failure<VerifyCustomerOtpResponse>(
        Error.Validation("CustomerOtp.InvalidOrExpired", "الكود غير صحيح أو منتهي الصلاحية."));
}
