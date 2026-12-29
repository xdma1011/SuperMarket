using SupermarketSystem.API.Common;
using SupermarketSystem.Application.Authentication.Login;
using SupermarketSystem.Application.Authentication.Passkeys;

namespace SupermarketSystem.API.Endpoints;

/// <summary>دخول لوحة الإدارة بالبصمة (WebAuthn). المواقع المسموحة نفس قائمة CORS (Cors:AdditionalOrigins)، وعنوان السيرفر نفسه لو بيقدّم اللوحة - المتصفح بيطلب HTTPS إلا على localhost.</summary>
public static class PasskeyEndpoints
{
    public static IEndpointRouteBuilder MapPasskeyEndpoints(this IEndpointRouteBuilder app, IReadOnlyCollection<string> allowedOrigins)
    {
        var login = app.MapGroup("/api/v1/auth/passkeys/login").WithTags("Authentication").AllowAnonymous()
            .RequireRateLimiting(RateLimitingExtensions.Login);

        login.MapPost("/options", (PasskeyHandler handler) => Results.Ok(handler.BeginLogin()))
            .WithName("BeginPasskeyLogin")
            .WithSummary("تحدّي عشوائي لمرة وحدة للدخول بالبصمة.")
            .Produces<PasskeyChallengeDto>(StatusCodes.Status200OK);

        login.MapPost("/", async (PasskeyLoginRequest request, HttpContext http, PasskeyHandler handler, CancellationToken cancellationToken) =>
            {
                var device = http.Request.Headers.UserAgent.ToString();
                var command = new PasskeyLoginCommand(
                    request.Challenge, request.CredentialId, request.ClientDataJson, request.AuthenticatorData, request.Signature, request.BranchId,
                    http.Connection.RemoteIpAddress?.ToString(), string.IsNullOrWhiteSpace(device) ? null : device);
                return (await handler.LoginAsync(command, http.AdminWebOrigins(allowedOrigins), cancellationToken)).ToHttpResult();
            })
            .WithName("PasskeyLogin")
            .WithSummary("دخول بالبصمة - نفس جلسة الدخول العادي.")
            .Produces<LoginResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // بلا صلاحية معيّنة: كل مستخدم بيدير بصماته هو بس.
        var mine = app.MapGroup("/api/v1/auth/passkeys").WithTags("Authentication");

        mine.MapGet("/", async (PasskeyHandler handler, CancellationToken cancellationToken) =>
                Results.Ok(await handler.ListMineAsync(cancellationToken)))
            .WithName("GetMyPasskeys")
            .WithSummary("الأجهزة المفعّل عليها الدخول بالبصمة لحسابي.")
            .Produces<IReadOnlyList<PasskeyDto>>(StatusCodes.Status200OK);

        mine.MapPost("/options", async (BeginPasskeyRegistrationCommand command, PasskeyHandler handler, CancellationToken cancellationToken) =>
                (await handler.BeginRegistrationAsync(command, cancellationToken)).ToHttpResult())
            .WithName("BeginPasskeyRegistration")
            .WithSummary("بداية تفعيل البصمة - لازم كلمة السر الحالية.")
            .Produces<PasskeyRegistrationOptionsDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        mine.MapPost("/", async (RegisterPasskeyCommand command, HttpContext http, PasskeyHandler handler, CancellationToken cancellationToken) =>
                (await handler.RegisterAsync(command, http.AdminWebOrigins(allowedOrigins), cancellationToken)).ToHttpResult())
            .WithName("RegisterPasskey")
            .WithSummary("حفظ مفتاح البصمة لهالجهاز.")
            .Produces<PasskeyDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        mine.MapDelete("/{passkeyId:guid}", async (Guid passkeyId, PasskeyHandler handler, CancellationToken cancellationToken) =>
                (await handler.DeleteMineAsync(passkeyId, cancellationToken)).ToHttpResult())
            .WithName("DeleteMyPasskey")
            .WithSummary("إيقاف البصمة لجهاز.")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    public sealed record PasskeyLoginRequest(
        string Challenge, string CredentialId, string ClientDataJson, string AuthenticatorData, string Signature, Guid? BranchId);
}
