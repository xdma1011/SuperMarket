using Microsoft.EntityFrameworkCore;

namespace SupermarketSystem.Infrastructure.Persistence;

public enum DatabaseProvider
{
    SqlServer,
    PostgreSql
}

/// <summary>
/// قاعدة البيانات بتنختار مرة وحدة عند تركيب المحل بالإعداد <c>Database:Provider</c> (SqlServer الافتراضي أو PostgreSql)
/// وبتضل عليها - ما في نقل بيانات بين النوعين. كل وحدة إلها Migrations لحالها.
/// </summary>
public static class DatabaseProviders
{
    public const string SettingKey = "Database:Provider";
    /// <summary>ملف جنب الـAPI بيكتبه <c>choose-database.bat</c> وقت تركيب المحل (مش بـgit).</summary>
    public const string LocalSettingsFile = "appsettings.Local.json";
    public const string PostgreSqlMigrationsAssembly = "SupermarketSystem.Infrastructure.PostgreSql";

    public static DatabaseProvider Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return DatabaseProvider.SqlServer;
        }

        // قيمة غلط لازم توقّف الإقلاع، مش ترجع بصمت لـSQL Server.
        return Enum.TryParse<DatabaseProvider>(value, ignoreCase: true, out var provider) && Enum.IsDefined(provider)
            ? provider
            : throw new InvalidOperationException($"قيمة {SettingKey} غير معروفة: '{value}'. المسموح: SqlServer أو PostgreSql.");
    }

    public static void Use(DbContextOptionsBuilder options, DatabaseProvider provider, string? connectionString)
    {
        if (provider == DatabaseProvider.PostgreSql)
        {
            // نفس سلوك datetime2: "timestamp without time zone" بلا اشتراط DateTimeKind - الكود كله بيخزّن UTC أصلًا.
            AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
            options.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(PostgreSqlMigrationsAssembly);
                npgsql.EnableRetryOnFailure();
            });
            return;
        }

        options.UseSqlServer(connectionString, sql =>
        {
            sql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
            // Transient-fault resilience. With a retrying execution strategy, explicit transactions must be wrapped via
            // CreateExecutionStrategy().ExecuteAsync (see TransactionalExecutor).
            sql.EnableRetryOnFailure();
        });
    }
}
