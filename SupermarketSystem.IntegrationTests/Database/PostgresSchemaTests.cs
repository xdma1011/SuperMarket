using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Domain.Common;
using SupermarketSystem.Infrastructure.Persistence;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Database;

/// <summary>على PostgreSQL بس: كل جدول فيه RowVersion لازم يكون عليه trigger، وإلا حماية التعديل المتزامن بتنطفي بصمت.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class PostgresSchemaTests : IntegrationTestBase
{
    public PostgresSchemaTests(DatabaseFixture fixture) : base(fixture) { }

    [Fact]
    public async Task كل_جدول_بـRowVersion_عليه_trigger_على_PostgreSQL()
    {
        using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!db.Database.IsNpgsql())
        {
            return;
        }

        var expected = db.Model.GetEntityTypes()
            .Where(t => typeof(IHasRowVersion).IsAssignableFrom(t.ClrType) || t.FindProperty("RowVersion") is not null)
            .Select(t => t.GetTableName()!)
            .Distinct().Order().ToList();
        var actual = await db.Database.SqlQueryRaw<string>(
            "SELECT c.relname AS \"Value\" FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid WHERE t.tgname = 'trg_row_version'")
            .ToListAsync();

        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual.Order().ToList());
    }
}
