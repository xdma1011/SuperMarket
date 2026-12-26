using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using SupermarketSystem.Infrastructure.Persistence;

namespace SupermarketSystem.IntegrationTests;

/// <summary>بيرجّع كل تواريخ بيانات المحل شهر لورا (سيناريوهات "الشهر السابق") - بيشتغل على SQL Server وPostgreSQL.</summary>
internal static class DateShifter
{
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "Users", "UserSessions", "UserLoginLogs", "UserBranches", "Roles", "Permissions", "RolePermissions",
        "SystemSettings", "Branches", "BranchDocumentSequences", "PaymentMethods", "UnitsOfMeasure", "__EFMigrationsHistory",
        "CustomerOtpCodes", "CustomerDeviceTokens"
    };

    public static async Task ShiftBackOneMonthAsync(AppDbContext db)
    {
        var quote = db.GetService<ISqlGenerationHelper>();
        var postgres = db.Database.IsNpgsql();
        string Q(string name) => quote.DelimitIdentifier(name);
        string Back(string column) => postgres ? $"{Q(column)} - interval '1 month'" : $"DATEADD(month, -1, {Q(column)})";

        var columns = db.Model.GetEntityTypes()
            .Where(t => t.GetTableName() is { } table && !Excluded.Contains(table))
            .SelectMany(t => t.GetProperties()
                .Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) is var type
                            && (type == typeof(DateTime) || type == typeof(DateOnly)))
                .Select(p => (Table: t.GetTableName()!, Column: p.GetColumnName())))
            .Distinct()
            .GroupBy(c => c.Table);

        foreach (var group in columns)
        {
            var sets = string.Join(", ", group.Select(c => $"{Q(c.Column)} = {Back(c.Column)}"));
            await ExecuteAsync(db, $"UPDATE {Q(group.Key)} SET {sets}");
        }

        var year = Q("PeriodYear");
        var month = Q("PeriodMonth");
        await ExecuteAsync(db,
            $"UPDATE {Q("Expenses")} SET {year} = CASE WHEN {month} = 1 THEN {year} - 1 ELSE {year} END, " +
            $"{month} = CASE WHEN {month} = 1 THEN 12 ELSE {month} - 1 END");
    }

    private static Task ExecuteAsync(AppDbContext db, string sql) => db.Database.ExecuteSqlRawAsync(sql);
}
