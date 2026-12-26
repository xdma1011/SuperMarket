using Microsoft.EntityFrameworkCore;

namespace SupermarketSystem.Infrastructure.PostgreSql;

/// <summary>
/// الفروقات بين الموديلين بمكان واحد: الـConfigurations مكتوبة بصياغة SQL Server، وهون بتتحوّل لـPostgreSQL.
/// </summary>
internal static class PostgresModel
{
    /// <summary>مقارنة نصوص بلا تفريق حروف كبيرة/صغيرة - زي الترتيب الافتراضي بـSQL Server (محتاج PostgreSQL 18 لـLIKE).</summary>
    public const string CaseInsensitive = "case_insensitive";

    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.HasCollation(CaseInsensitive, locale: "und-u-ks-level2", provider: "icu", deterministic: false);

        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                switch (property.GetColumnType())
                {
                    case "datetime2":
                        property.SetColumnType("timestamp without time zone");
                        break;
                    case "nvarchar(max)":
                        property.SetColumnType("text");
                        break;
                }

                if (property.ClrType == typeof(string))
                {
                    property.SetCollation(CaseInsensitive);
                }
            }

            foreach (var index in entity.GetIndexes())
            {
                if (index.GetFilter() is { } filter)
                {
                    index.SetFilter(Quote(filter));
                }
            }

            foreach (var check in entity.GetCheckConstraints().ToList())
            {
                var name = check.ModelName;
                var sql = Quote(check.Sql);
                entity.RemoveCheckConstraint(name);
                entity.AddCheckConstraint(name, sql);
            }
        }
    }

    /// <summary>[Column] → "Column".</summary>
    private static string Quote(string sql) => sql.Replace('[', '"').Replace(']', '"');
}
