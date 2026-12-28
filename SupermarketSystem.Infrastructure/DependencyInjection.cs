using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Sales.RejectedSales;
using SupermarketSystem.Infrastructure.Persistence;
using SupermarketSystem.Infrastructure.Persistence.Interceptors;
using SupermarketSystem.Infrastructure.PostgreSql;
using SupermarketSystem.Infrastructure.Services;

namespace SupermarketSystem.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // PlaceholderCurrentUserContext بقي بالكود عمدًا (Services/InfrastructureServices.cs)
        // — مفيد للاختبارات، بس ما عاد الموجود بالتسجيل الفعلي. هذا
        // السطر هو نقطة التبديل اللي تفعّل عزل الفروع فعليًا لأول مرة
        // بكل المشروع.
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserContext, RealCurrentUserContext>();
        services.AddScoped<IPermissionChecker, CachedPermissionChecker>();
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddScoped<AuditableEntitySaveChangesInterceptor>();

        var provider = DatabaseProviders.Parse(configuration[DatabaseProviders.SettingKey]);

        services.AddDbContext<AppDbContext>((serviceProvider, options) =>
        {
            DatabaseProviders.Use(options, provider, configuration.GetConnectionString("DefaultConnection"));

            options.AddInterceptors(serviceProvider.GetRequiredService<AuditableEntitySaveChangesInterceptor>());

            // No lazy loading, per the Architecture Review's EF performance rules.
        });

        AddDatabaseSpecificServices(services, provider);

        services.AddScoped<IApplicationDbContext>(provider => provider.GetRequiredService<AppDbContext>());

        // Settings cache + POS policy. Scoped (not singleton) because
        // CachedSettingsProvider depends on the scoped AppDbContext for
        // cache misses; the IMemoryCache backing it is a singleton, so the
        // cache itself survives across requests as intended.
        services.AddMemoryCache();
        services.AddScoped<ISettingsProvider, CachedSettingsProvider>();
        services.AddScoped<IPosPolicyService, PosPolicyService>();

        // Sale-critical seams: atomic stock decrement and explicit
        // transaction boundaries. See IStockOperations for why these are
        // not expressible through IApplicationDbContext alone.
        services.AddScoped<ISaleInvoiceOperations, SaleInvoiceOperations>();
        services.AddScoped<IRejectedSaleRecorder, RejectedSaleRecorder>();
        services.AddScoped<ITransactionalExecutor, TransactionalExecutor>();

        // مُرسِل تلغرام — HttpClient مخصص (typed client)، بلا base address
        // ثابت (الرابط الكامل يُبنى بالتوكن جوّا SendAsync نفسها).
        services.AddHttpClient<INotificationSender, TelegramNotificationSender>();

        // بوت تلغرام لتسجيل دخول الزبائن (OTP) — منفصل عن بوت تنبيهات
        // الإدارة أعلاه (راجع تعليق TelegramBotClient).
        services.AddHttpClient<ITelegramBotClient, TelegramBotClient>();

        // Firebase Push Notifications - typed HttpClient قياسي (بلا Singleton
        // مخصص لتفادي تعقيد دورة حياة HttpClientFactory - تخزين access
        // token المؤقت بالذاكرة يعمل ضمن نطاق كل طلب، راجع تعليق
        // FirebasePushNotificationSender).
        services.AddHttpClient<IPushNotificationSender, FirebasePushNotificationSender>();

        services.AddHostedService<DailyBackupBackgroundService>();
        services.AddHostedService<PendingReviewEscalationBackgroundService>();
        services.AddHostedService<PartnerStatementBackgroundService>();
        services.AddHostedService<WeeklyActivityDigestBackgroundService>();
        services.AddHostedService<AlertDigestBackgroundService>();

        // مزوّدو قراءة فاتورة الشراء بالذكاء الاصطناعي — بترتيب الأولوية
        // بالضبط: Gemini، ثم Gemini Flash، ثم Claude (خط دفاع أخير).
        // ترتيب التسجيل هون هو نفسه ترتيب IEnumerable<IInvoiceOcrProvider>
        // اللي الخطوة الجاية (FallbackInvoiceOcrService) رح تعتمد عليه —
        // بلا أي منطق ترتيب إضافي بالمستهلِك، الترتيب متضمَّن هون فقط.
        services.AddHttpClient<GeminiProInvoiceOcrProvider>();
        services.AddScoped<IInvoiceOcrProvider>(sp => sp.GetRequiredService<GeminiProInvoiceOcrProvider>());

        services.AddHttpClient<GeminiFlashInvoiceOcrProvider>();
        services.AddScoped<IInvoiceOcrProvider>(sp => sp.GetRequiredService<GeminiFlashInvoiceOcrProvider>());

        services.AddHttpClient<ClaudeInvoiceOcrProvider>();
        services.AddScoped<IInvoiceOcrProvider>(sp => sp.GetRequiredService<ClaudeInvoiceOcrProvider>());

        services.AddScoped<IImageStorageService, ImageSharpWebPStorageService>();

        // بلا حالة وآمن للاستخدام المتزامن — Singleton كافٍ.
        services.AddSingleton<IPasswordHasher, AspNetPasswordHasher>();

        // === المصادقة ===
        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddSingleton<IPasskeyChallengeStore, PasskeyChallengeStore>();

        // توكن هوية الزبون (بعد نجاح OTP) — يعيد استخدام نفس مفتاح التوقيع،
        // بلا حالة، Singleton كافٍ (راجع تعليق CustomerAuthTokenService).
        services.AddSingleton<ICustomerAuthTokenService, CustomerAuthTokenService>();

        // توكن QR ثابت لهوية الزبون (منع تلاعب رقم هاتف يدوي بالكاشير).
        services.AddSingleton<IQrTokenService, QrTokenService>();

        var jwtOptions = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();

        if (string.IsNullOrWhiteSpace(jwtOptions.SigningKey))
        {
            // فشل صريح وقت الإقلاع أفضل بما لا يقاس من مفتاح افتراضي مدسوس
            // بالكود: مفتاح افتراضي معناه نظام "شغّال" بتوكنات يقدر أي حد
            // عنده نسخة من الكود يزوّرها — عطل صامت وكارثي. نفس المنطق
            // بالضبط الموجود بمنشئ JwtTokenService، موحَّد هون كمان بدل
            // fallback صامت لمفتاح placeholder كان يخلي وسيط المصادقة
            // يشتغل فعليًا بمفتاح معروف للجميع.
            throw new InvalidOperationException(
                $"مفتاح توقيع التوكن غير مُعدّ. أضف '{JwtOptions.SectionName}:SigningKey' بالإعدادات أو بمتغيّرات البيئة.");
        }

        // الوسيط بيتحقق من التوقيع والصلاحية قبل ما يوصل الطلب لأي handler.
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwtOptions.Issuer,
                    ValidAudience = jwtOptions.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(
                        Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),

                    // صفر تسامح زمني: الافتراضي بالمكتبة 5 دقائق، يعني توكن
                    // "منتهي" بيضل مقبولًا 5 دقائق إضافية — يناقض مباشرةً
                    // سبب اختيارنا عمرًا قصيرًا أصلًا.
                    ClockSkew = TimeSpan.Zero
                };

                // طرد فوري: الجلسة والمستخدم يُفحصان حيًّا بكل طلب - راجع ActiveSessionValidator.
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = ActiveSessionValidator.ValidateAsync
                };
            })
            .AddScheme<AuthenticationSchemeOptions, CustomerAuthenticationHandler>(CustomerAuthentication.Scheme, configureOptions: null);

        // FallbackPolicy لا MapGroup("").RequireAuthorization() — الأخيرة
        // كانت الخطة الأصلية، وتبيّن أثناء التنفيذ إنها لا تشتغل فعليًا:
        // MapGroup("") بيرجّع builder جديد بيطبّق بس على endpoints تتسجّل
        // من خلاله هو، لا بأثر رجعي على endpoints مسجَّلة أصلًا عبر
        // app.MapXxxEndpoints() (كل الـendpoints الحالية بالمشروع). هذا هو
        // الآلية المدعومة رسميًا من ASP.NET Core لتطبيق "مصادقة افتراضية
        // على كل شي" بغض النظر عن طريقة التسجيل — أي endpoint جديد يُنسى
        // منه AllowAnonymous صراحةً بيُرفض تلقائيًا، لا يبقى مفتوحًا بصمت.
        services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();

            // تطبيق الزبائن: هوية الزبون حصرًا (راجع CustomerAuthentication).
            options.AddPolicy(CustomerAuthentication.Policy, policy => policy
                .AddAuthenticationSchemes(CustomerAuthentication.Scheme)
                .RequireAuthenticatedUser());
        });

        return services;
    }

    /// <summary>الخدمات اللي إلها SQL خاص بكل قاعدة - أي خدمة جديدة فيها SQL يدوي بتنضاف هون بنسختين.</summary>
    private static void AddDatabaseSpecificServices(IServiceCollection services, DatabaseProvider provider)
    {
        if (provider == DatabaseProvider.PostgreSql)
        {
            services.AddScoped<IDocumentNumberGenerator, PostgresDocumentNumberGenerator>();
            services.AddScoped<IStockOperations, PostgresStockOperations>();
            services.AddScoped<ICatalogVersionService, PostgresCatalogVersionService>();
            services.AddScoped<SupermarketSystem.Application.Partners.IPartnerLock, PostgresPartnerLock>();
            services.AddScoped<IBackupService, PostgresBackupService>();
            return;
        }

        services.AddScoped<IDocumentNumberGenerator, DocumentNumberGenerator>();
        services.AddScoped<IStockOperations, StockOperations>();
        services.AddScoped<ICatalogVersionService, SqlCatalogVersionService>();
        services.AddScoped<SupermarketSystem.Application.Partners.IPartnerLock, PartnerLock>();
        services.AddScoped<IBackupService, SqlServerBackupService>();
    }
}
