using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Infrastructure.Persistence;

namespace SupermarketSystem.Infrastructure.Services;

/// <summary>
/// هوية زبون التطبيق (توكن verify-otp) كـscheme لحاله، مش الافتراضي: توكن موظف ما بيفتح endpoints الزبون، وتوكن زبون ما بيفتح أي endpoint
/// للموظفين. الـclaims بأسماء خاصة عمدًا (لا sub ولا NameIdentifier) - عشان ICurrentUserContext يضل "بلا مستخدم وبلا فرع" وما
/// ينلخبط زبون بموظف.
/// </summary>
public static class CustomerAuthentication
{
    public const string Scheme = "Customer";
    public const string Policy = "Customer";
    public const string CustomerIdClaim = "app_customer_id";
}

internal sealed class CustomerAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    ICustomerAuthTokenService tokenService, IServiceScopeFactory scopeFactory)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    private const string Bearer = "Bearer ";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        if (tokenService.ValidateAccessToken(header[Bearer.Length..].Trim()) is not { } identity)
        {
            return AuthenticateResult.Fail("Invalid or expired customer token.");
        }

        // scope منفصل: AppDbContext بيجمّد هوية المستخدم وقت إنشائه (نفس سبب ActiveSessionValidator).
        // محظور = بيدخل ويشوف طلباته، والمنع عند تقديم الطلب نفسه برسالة واضحة.
        await using var scope = scopeFactory.CreateAsyncScope();
        var exists = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Customers.AsNoTracking()
            .AnyAsync(c => c.Id == identity.CustomerId && !c.IsDeleted, Context.RequestAborted);
        if (!exists)
        {
            return AuthenticateResult.Fail("Customer no longer exists.");
        }

        var claims = new ClaimsIdentity(
            [new Claim(CustomerAuthentication.CustomerIdClaim, identity.CustomerId.ToString())], CustomerAuthentication.Scheme);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(claims), CustomerAuthentication.Scheme));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        return Response.WriteAsJsonAsync(new
        {
            type = "https://tools.ietf.org/html/rfc9110#section-15.5.2",
            title = "Customer.LoginRequired",
            status = 401,
            detail = "سجّل دخول برقم هاتفك أول."
        }, Context.RequestAborted);
    }
}
