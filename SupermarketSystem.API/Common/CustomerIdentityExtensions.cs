using System.Security.Claims;
using SupermarketSystem.Infrastructure.Services;

namespace SupermarketSystem.API.Common;

/// <summary>
/// حماية endpoints تطبيق الزبائن (23/12/2026): لازم توكن زبون، و<c>customerId</c> بالمسار لازم يكون هو نفسه صاحب التوكن -
/// معرفة رقم زبون ما بتكفي لقراءة طلباته أو الطلب باسمه.
/// </summary>
public static class CustomerIdentityExtensions
{
    public static RouteHandlerBuilder RequireCustomer(this RouteHandlerBuilder builder) => builder
        .RequireAuthorization(CustomerAuthentication.Policy)
        .AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var routeCustomerId = http.GetRouteValue("customerId")?.ToString();
            return routeCustomerId is null || (Guid.TryParse(routeCustomerId, out var id) && id == http.User.CustomerId())
                ? await next(context)
                : Results.Problem(
                    title: "Customer.NotYourAccount", detail: "هالبيانات لزبون تاني.", statusCode: StatusCodes.Status403Forbidden);
        })
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

    /// <summary>صاحب التوكن. بينادى بس على endpoint عليه <see cref="RequireCustomer"/>.</summary>
    public static Guid CustomerId(this ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(CustomerAuthentication.CustomerIdClaim)!);
}
