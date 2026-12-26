using SupermarketSystem.API.Common;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.System.BootstrapAdmin;
using SupermarketSystem.Application.System.GetAdminSettings;
using SupermarketSystem.Application.System.GetSecretSettings;
using SupermarketSystem.Application.System.TimeSettings;
using SupermarketSystem.Application.System.UpdateAdminSetting;
using SupermarketSystem.Application.System.UpdateSecretSetting;

namespace SupermarketSystem.API.Endpoints;

public static class SystemEndpoints
{
    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/system/bootstrap-admin", async (
            BootstrapAdminHandler handler,
            IConfiguration configuration,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(cancellationToken, configuration["Bootstrap:AdminPassword"]);
            return result.ToHttpResult();
        })
        .WithName("BootstrapAdmin")
        .WithTags("System")
        .AllowAnonymous()
        .WithSummary("ينشئ فرعًا رئيسيًا ومستخدمًا إداريًا كامل الصلاحيات دفعة واحدة - يعمل مرة واحدة فقط على نظام فارغ تمامًا.")
        .Produces<BootstrapAdminResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapGet("/api/v1/system/admin-settings", async (
            GetAdminSettingsHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(cancellationToken);
            return Results.Ok(result);
        })
        .WithName("GetAdminSettings")
        .WithTags("System")
        .RequirePermission(PermissionCodes.SystemSettingsManage)
        .WithSummary("يجلب قائمة الإعدادات الحسّاسة القابلة للتعديل من صفحة الإعدادات (whitelist صريحة).")
        .Produces<GetAdminSettingsResponse>(StatusCodes.Status200OK);

        app.MapPut("/api/v1/system/admin-settings", async (
            UpdateAdminSettingRequest request,
            UpdateAdminSettingHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(new UpdateAdminSettingCommand(request.Key, request.Value), cancellationToken);
            return result.ToHttpResult();
        })
        .WithName("UpdateAdminSetting")
        .WithTags("System")
        .RequirePermission(PermissionCodes.SystemSettingsManage)
        .WithSummary("يعدّل قيمة إعداد حسّاس واحد (Key ضمن whitelist صريحة فقط).")
        .Produces<UpdateAdminSettingResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        app.MapGet("/api/v1/system/secrets", async (
            GetSecretSettingsHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(cancellationToken);
            return Results.Ok(result);
        })
        .WithName("GetSecretSettings")
        .WithTags("System")
        .RequirePermission(PermissionCodes.SystemSettingsManage)
        .WithSummary("يجلب حالة المفاتيح السرّية (مُعدّ/غير مُعدّ فقط - القيمة نفسها لا ترجع أبدًا).")
        .Produces<GetSecretSettingsResponse>(StatusCodes.Status200OK);

        app.MapPut("/api/v1/system/secrets", async (
            UpdateSecretSettingRequest request,
            UpdateSecretSettingHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(new UpdateSecretSettingCommand(request.Key, request.Value), cancellationToken);
            return result.ToHttpResult();
        })
        .WithName("UpdateSecretSetting")
        .WithTags("System")
        .RequirePermission(PermissionCodes.SystemSettingsManage)
        .WithSummary("يحدّث قيمة مفتاح سرّي واحد (Key ضمن whitelist صريحة فقط).")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest);

        // توقيت المحل (29/9/2026): القراءة بلا دخول (لوحة الإدارة بتحتاجه قبل الدخول لعرض الأوقات، والكاشير كمان) -
        // مش سر. التعديل = إعدادات حسّاسة.
        app.MapGet("/api/v1/system/time-settings", async (GetTimeSettingsHandler handler, CancellationToken cancellationToken) =>
                Results.Ok(await handler.HandleAsync(cancellationToken)))
            .WithName("GetTimeSettings")
            .WithTags("System")
            .AllowAnonymous()
            .WithSummary("توقيت المحل: المنطقة، الفرق اليدوي (لو محدَّد)، والفرق المطبَّق هلق بالدقائق.")
            .Produces<TimeSettingsDto>(StatusCodes.Status200OK);

        app.MapPut("/api/v1/system/time-settings", async (UpdateTimeSettingsCommand command, UpdateTimeSettingsHandler handler, CancellationToken cancellationToken) =>
                (await handler.HandleAsync(command, cancellationToken)).ToHttpResult())
            .WithName("UpdateTimeSettings")
            .WithTags("System")
            .RequirePermission(PermissionCodes.SystemSettingsManage)
            .WithSummary("يعدّل منطقة المحل الزمنية و/أو فرق يدوي ثابت عن UTC (بيغلب المنطقة - للتوقيت الشتوي/الصيفي بالأردن).")
            .Produces<TimeSettingsDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        return app;
    }

    public sealed record UpdateAdminSettingRequest(string Key, string Value);
    public sealed record UpdateSecretSettingRequest(string Key, string Value);
}
