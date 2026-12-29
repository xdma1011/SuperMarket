namespace SupermarketSystem.API.Common;

/// <summary>
/// لوحة الإدارة من نفس عنوان الـAPI (28/12/2026): لو ملفاتها المبنية موجودة بـwwwroot (run\14-publish-one-site.bat) السيرفر بيقدّمها،
/// فالمتصفح بيشوف موقع واحد وما في CORS أصلًا. بلا wwwroot (التطوير بـng serve) ما بيتغيّر ولا إشي.
/// </summary>
public static class AdminWebHosting
{
    private const string IndexFile = "index.html";

    /// <summary>مسارات السيرفر: لو مش موجودة بترجع 404، مش صفحة اللوحة.</summary>
    private static readonly string[] ServerPaths = ["/api", "/swagger", "/health"];

    private static bool HasAdminWeb(IWebHostEnvironment environment) => environment.WebRootFileProvider.GetFileInfo(IndexFile).Exists;

    public static void UseAdminWebFiles(this WebApplication app)
    {
        if (!HasAdminWeb(app.Environment))
        {
            return;
        }

        app.UseDefaultFiles();
        app.UseStaticFiles(FileOptions);
    }

    /// <summary>رابط صفحة باللوحة (زي /sales) بيفتح index.html، وAngular بيكمّل. لازم بعد كل الـendpoints.</summary>
    public static void MapAdminWebPages(this WebApplication app)
    {
        if (!HasAdminWeb(app.Environment))
        {
            return;
        }

        foreach (var path in ServerPaths)
        {
            app.MapFallback(path + "/{**rest}", () => Results.NotFound()).AllowAnonymous();
        }

        app.MapFallbackToFile(IndexFile, FileOptions).AllowAnonymous();
    }

    /// <summary>
    /// مواقع اللوحة المسموحة للدخول بالبصمة: القائمة الثابتة، وعنوان السيرفر نفسه لو هو اللي بيقدّم اللوحة. الـHost بيكتبه المتصل، بس ما بيفيد
    /// موقع مزوّر: المتصفح ما بيوقّع ببصمة موقع لموقع تاني (rpId محفوظ مع البصمة وبينفحص). خلف عاكس بيفك HTTPS العنوان بيطلع http - حطه بـCors:AdditionalOrigins.
    /// </summary>
    public static IReadOnlyCollection<string> AdminWebOrigins(this HttpContext context, IReadOnlyCollection<string> configured) =>
        HasAdminWeb(context.RequestServices.GetRequiredService<IWebHostEnvironment>())
            ? [.. configured, $"{context.Request.Scheme}://{context.Request.Host}"]
            : configured;

    // المتصفح بيسأل عن نسخة أحدث كل مرة، وإلا بعد التحديث بيضل فاتح لوحة قديمة.
    private static StaticFileOptions FileOptions => new()
    {
        OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache"
    };
}
