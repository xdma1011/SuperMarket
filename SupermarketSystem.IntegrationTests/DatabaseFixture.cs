using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Respawn;
using SupermarketSystem.Application.Authentication.Login;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Domain.Branches;
using SupermarketSystem.Domain.Identity;
using SupermarketSystem.Infrastructure.Persistence;

namespace SupermarketSystem.IntegrationTests;

/// <summary>
/// قاعدة بيانات اختبار واحدة مشتركة بكل تشغيلة اختبارات (SQL Server
/// بحاوية Docker منفصلة تمامًا عن قاعدة بيانات المستخدم الحقيقية —
/// راجع CLAUDE.md §1.1). تُبنى مرة وحدة: migrate بالـmigrations الفعلية
/// الموجودة بالمشروع (بلا أي SQL يدوي)، ثم بذر مستخدم اختبار Master Admin
/// وفرع اختبار ثابتين — يبقيان طول التشغيلة (مُستثنيان من التصفير بين
/// الاختبارات) لأن كل اختبار محتاجهم لتسجيل الدخول.
///
/// التصفير بين كل اختبار (Respawn) بيشمل كل الجداول الأخرى (منتجات، مبيعات،
/// مخزون، إلخ) — كل اختبار يبلش من قاعدة بيانات نظيفة من ناحية البيانات
/// التجارية، بلا الحاجة لإعادة تشغيل migrations كل مرة.
/// </summary>
public sealed class DatabaseFixture : IAsyncLifetime
{
    // اسم القاعدة قابل للتبديل عبر متغيّر بيئة (INTEGRATION_TEST_DB_NAME) —
    // بلا أي تعديل على هذا الملف. مفيد لتشغيل عدة تشغيلات اختبار متوازية
    // (worktrees مختلفة) بأمان ضد نفس حاوية SQL Server، كل واحدة بقاعدتها
    // المنطقية الخاصة، بلا تعارض على تصفير Respawn لبعضها.
    //
    // INTEGRATION_TEST_CONNECTION_STRING (اختياري) بيستبدل الاتصال كامل - لتشغيل
    // الاختبارات على SQL Server محلي بلا Docker. حماية إلزامية: Respawn بيمسح كل
    // البيانات بين الاختبارات، فاسم القاعدة لازم يحتوي "test" وإلا بنرفض نشتغل
    // (ما بنخاطر بقاعدة المحل الحقيقية بسبب غلطة بمتغيّر بيئة).
    private static readonly string ConnectionString = ResolveConnectionString();

    /// <summary>INTEGRATION_TEST_PROVIDER=PostgreSql بيشغّل نفس الاختبارات على PostgreSQL (الافتراضي SQL Server).</summary>
    internal static readonly DatabaseProvider Provider =
        DatabaseProviders.Parse(Environment.GetEnvironmentVariable("INTEGRATION_TEST_PROVIDER"));

    private static string ResolveConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable("INTEGRATION_TEST_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString =
                $"Server=127.0.0.1,14330;Database={Environment.GetEnvironmentVariable("INTEGRATION_TEST_DB_NAME") ?? "sprmrkt_integration_tests"};User Id=sa;Password=Test_Only_P@ss123;TrustServerCertificate=True;";
        }

        // Provider مش متهيّأ لسا هون (ترتيب تهيئة الـstatic)، فبنقرأ المتغيّر مباشرة.
        var database = DatabaseProviders.Parse(Environment.GetEnvironmentVariable("INTEGRATION_TEST_PROVIDER")) == DatabaseProvider.PostgreSql
            ? new Npgsql.NpgsqlConnectionStringBuilder(connectionString).Database
            : new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString).InitialCatalog;
        if (string.IsNullOrWhiteSpace(database) || !database.Contains("test", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"رفض تشغيل الاختبارات على القاعدة '{database}': الاختبارات بتمسح كل البيانات، واسم قاعدة الاختبار لازم يحتوي 'test'.");
        }

        return connectionString;
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private Respawner _respawner = null!;

    public CustomWebApplicationFactory Factory { get; private set; } = null!;

    public Guid AdminUserId { get; private set; }
    public Guid TestBranchId { get; private set; }
    public const string AdminUsername = "test.admin";
    public const string AdminPassword = "Test_Admin_P@ss123!";

    private static readonly Guid MasterAdminRoleId = Guid.Parse("50e6125a-cac0-4d82-a0b8-9f3c6fff59d7");

    public async Task InitializeAsync()
    {
        Factory = new CustomWebApplicationFactory(ConnectionString);

        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.MigrateAsync();
            // أرشفة التشغيلة السابقة ووضع الاسترجاع أوامر SQL Server بس.
            if (Provider == DatabaseProvider.SqlServer)
            {
                await EnsureSimpleRecoveryAsync(db);
                await ArchivePreviousRunAsync(db);
            }
            await SeedFixedDataAsync(scope.ServiceProvider);
        }

        await using var connection = await OpenConnectionAsync();
        _respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
        {
            DbAdapter = Provider == DatabaseProvider.PostgreSql ? DbAdapter.Postgres : DbAdapter.SqlServer,
            TablesToIgnore =
            [
                "__EFMigrationsHistory",
                // مرجعية مبذورة عبر HasData بالـmigrations نفسها — تصفيرها
                // بيمسحها نهائيًا بلا رجعة (Respawn ما بيعرف يعيد بذرها،
                // هذا شغل الـmigrations لا الاختبارات).
                "Permissions", "Roles", "RolePermissions",
                "PaymentMethods", "UnitsOfMeasure",
                // أنواع المصاريف (29/9/2026): الستة المبذورة بتنمسح نهائيًا لو انصفّرت. الاختبارات بتضيف أنواع
                // بأسماء فريدة (Guid) - فتراكمها بين التشغيلات ما بيكسر شي.
                "ExpenseTypes",
                // مستخدم ودور وفرع الاختبار الثابتين المبذورين هون فوق.
                "Users", "UserRoles", "UserBranches", "Branches"
            ]
        });
    }

    /// <summary>
    /// قاعدة الاختبار بوضع استرجاع SIMPLE (22/10/2026): بوضع FULL الافتراضي وبلا نسخ سجل، ملف سجل المعاملات بيكبر بلا حد مع كل تشغيلة
    /// (وصل 13 GB وملّا القرص واخد التشغيل الطويل بـ"transaction log is full"). النسخ الاحتياطي الكامل (COPY_ONLY) اللي بنأخذه قبل التصفير
    /// ما بيتأثر. بس لقواعد اسمها فيها "test" (الـfixture بيرفض غيرها أصلًا)؛ فشله ما بيوقف الاختبارات.
    /// </summary>
    private static async Task EnsureSimpleRecoveryAsync(AppDbContext db)
    {
        try
        {
            var database = db.Database.GetDbConnection().Database;
            if (!database.Contains("test", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

#pragma warning disable EF1002 // اسم القاعدة من الـconnection string نفسه (متحقق إنه فيه "test").
            await db.Database.ExecuteSqlRawAsync($"ALTER DATABASE [{database.Replace("]", "]]")}] SET RECOVERY SIMPLE");
#pragma warning restore EF1002
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[اختبارات] تعذّر ضبط وضع الاسترجاع SIMPLE (ما بيوقف الاختبارات): {ex.Message}");
        }
    }

    /// <summary>
    /// "الداتا تبعت التست خليها، لا تمسح شي" (صاحب المشروع 29/9/2026): الاختبارات لازم تبلّش كل مرة من قاعدة نظيفة
    /// (Respawn)، فقبل ما هالتشغيلة تمسح أي إشي، بياخد نسخة احتياطية كاملة من اللي خلّفته التشغيلة اللي قبلها
    /// (sprmrkt_test_archive_&lt;التاريخ&gt;.bak بمجلد النسخ الافتراضي لـSQL Server). قاعدة فاضية ما إلها نسخة. فشل النسخ
    /// ما بيوقف الاختبارات (بيتسجّل بس). ترجيعها: RESTORE DATABASE بأي اسم **بلا** "test" - هيك الاختبارات بترفض تلمسها.
    /// </summary>
    private static async Task ArchivePreviousRunAsync(AppDbContext db)
    {
        try
        {
            // أي صف بأي جدول بيتصفّر (مش بس بيع/منتجات) - نفس قائمة الاستثناء تبع Respawn تحت.
            var rows = await db.Database.SqlQueryRaw<long>(@"
                SELECT COALESCE(SUM(p.rows), 0) AS Value FROM sys.tables t
                JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
                WHERE t.is_ms_shipped = 0 AND t.temporal_type <> 1 AND t.name NOT IN (
                    '__EFMigrationsHistory', 'Permissions', 'Roles', 'RolePermissions', 'PaymentMethods',
                    'UnitsOfMeasure', 'ExpenseTypes', 'Users', 'UserRoles', 'UserBranches', 'Branches')").SingleAsync();
            if (rows == 0)
            {
                return;
            }

            var database = db.Database.GetDbConnection().Database;
            var file = $"sprmrkt_test_archive_{DateTime.Now:yyyyMMdd_HHmmss}.bak";
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
#pragma warning disable EF1002 // اسم القاعدة من الـconnection string نفسه (متحقق إنه فيه "test")، والملف مولَّد هون.
            await db.Database.ExecuteSqlRawAsync(
                $"BACKUP DATABASE [{database.Replace("]", "]]")}] TO DISK = N'{file}' WITH COPY_ONLY, INIT");
#pragma warning restore EF1002
            Console.WriteLine($"[اختبارات] بيانات التشغيلة السابقة انحفظت بـ{file} قبل التصفير.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[اختبارات] ما قدرت أحفظ نسخة من بيانات التشغيلة السابقة: {ex.Message}");
        }
    }

    private async Task SeedFixedDataAsync(IServiceProvider services)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var passwordHasher = services.GetRequiredService<IPasswordHasher>();

        var existingAdmin = await db.Set<User>()
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Username == AdminUsername);

        var existingBranch = await db.Set<Branch>()
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(b => b.Code == "TST");

        if (existingAdmin is not null && existingBranch is not null)
        {
            // مبذورة أصلًا من تشغيلة سابقة بنفس القاعدة (الجداول دي مستثناة من التصفير).
            AdminUserId = existingAdmin.Id;
            TestBranchId = existingBranch.Id;
            return;
        }

        var branch = new Branch("فرع الاختبار", "TST", address: null, phoneNumber: null);
        db.Set<Branch>().Add(branch);

        var admin = new User("مدير الاختبار", AdminUsername, "test.admin@local.invalid");
        admin.SetPasswordHash(passwordHasher.Hash(AdminPassword));
        db.Set<User>().Add(admin);

        await db.SaveChangesAsync();

        db.Set<UserRole>().Add(new UserRole(admin.Id, MasterAdminRoleId, branchId: null));
        db.Set<UserBranch>().Add(new UserBranch(admin.Id, branch.Id, isDefault: true));
        await db.SaveChangesAsync();

        AdminUserId = admin.Id;
        TestBranchId = branch.Id;
    }

    /// <summary>يصفّر كل البيانات التجارية بين الاختبارات (راجع TablesToIgnore).</summary>
    public async Task ResetDatabaseAsync()
    {
        await using var connection = await OpenConnectionAsync();
        await _respawner.ResetAsync(connection);
    }

    private static async Task<System.Data.Common.DbConnection> OpenConnectionAsync()
    {
        System.Data.Common.DbConnection connection = Provider == DatabaseProvider.PostgreSql
            ? new Npgsql.NpgsqlConnection(ConnectionString)
            : new Microsoft.Data.SqlClient.SqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>
    /// HttpClient حقيقي مسجَّل دخول فعليًا (عبر /api/v1/auth/login الحقيقي،
    /// لا توكن مصطنع يدويًا) بصلاحيات Master Admin الكاملة — كافي لأي
    /// endpoint محمي تقريبًا. اختبارات صلاحيات أضيق (403) تبني توكن مستخدم
    /// أقل صلاحية بذاتها.
    /// </summary>
    public async Task<HttpClient> CreateAuthenticatedClientAsync()
    {
        var client = Factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            Username = AdminUsername,
            Password = AdminPassword,
            AppType = "Admin",
            BranchId = TestBranchId
        });

        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", login!.AccessToken);

        return client;
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
    }
}
