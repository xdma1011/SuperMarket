namespace SupermarketSystem.Application.Common.Interfaces;

public sealed record CustomerAccessTokenResult(string Token, DateTime ExpiresAtUtc);

/// <summary>
/// توكن هوية الزبون بعد نجاح تحقق OTP - منفصل تمامًا عن ITokenService
/// (مصادقة الموظفين/الكاشير)، عمدًا: الزبون لا يملك سجل User بجدول
/// الهوية الإدارية، ولا صلاحيات RBAC، ولا جلسة UserSession قابلة
/// للإبطال الفوري - فقط إثبات "هذا الطلب من صاحب رقم الهاتف X فعلًا"
/// بعد التحقق عبر تلغرام.
///
/// مفروض على كل endpoints تطبيق الزبائن (CustomerAuthentication + RequireCustomer).
/// </summary>
public interface ICustomerAuthTokenService
{
    CustomerAccessTokenResult CreateAccessToken(Guid customerId, string phone);

    /// <summary>يرجّع (CustomerId, Phone) لو التوكن صالح وموقَّع بشكل صحيح وغير منتهٍ، وإلا null.</summary>
    (Guid CustomerId, string Phone)? ValidateAccessToken(string token);
}
