using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Partners;
using SupermarketSystem.Domain.Common;
using SupermarketSystem.Infrastructure.Persistence;
using SupermarketSystem.Infrastructure.Services;

namespace SupermarketSystem.Infrastructure.PostgreSql;

/// <summary>نظير <see cref="DocumentNumberGenerator"/>: جملة UPDATE وحدة بتقفل صف (فرع، نوع) وبترجّع الرقم.</summary>
public sealed class PostgresDocumentNumberGenerator : IDocumentNumberGenerator
{
    private readonly AppDbContext _context;

    public PostgresDocumentNumberGenerator(AppDbContext context) => _context = context;

    public async Task<string> GetNextNumberAsync(Guid branchId, DocumentType documentType, CancellationToken cancellationToken)
    {
        var connection = _context.Database.GetDbConnection();
        await _context.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE "BranchDocumentSequences"
                SET "CurrentValue" = "CurrentValue" + 1
                WHERE "BranchId" = @branchId AND "DocumentType" = @documentType
                RETURNING "CurrentValue";
                """;
            command.Transaction = _context.Database.CurrentTransaction?.GetDbTransaction();
            command.Parameters.Add(new NpgsqlParameter("branchId", branchId));
            command.Parameters.Add(new NpgsqlParameter("documentType", (int)documentType));

            var result = await command.ExecuteScalarAsync(cancellationToken);
            if (result is null or DBNull)
            {
                throw new InvalidOperationException(
                    $"No document sequence exists for branch {branchId} and document type {documentType}. " +
                    "Sequence rows must be provisioned when the branch is created.");
            }

            return DocumentNumberGenerator.Format(documentType, Convert.ToInt64(result));
        }
        finally
        {
            await _context.Database.CloseConnectionAsync();
        }
    }
}

/// <summary>نظير <see cref="PartnerLock"/>: FOR UPDATE على صف الشريك لآخر المعاملة.</summary>
public sealed class PostgresPartnerLock : IPartnerLock
{
    private readonly AppDbContext _context;

    public PostgresPartnerLock(AppDbContext context) => _context = context;

    public async Task LockAsync(Guid partnerId, CancellationToken cancellationToken)
    {
        if (_context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("قفل الشريك لازم يكون جوّا معاملة (ITransactionalExecutor).");
        }

        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"""SELECT 1 FROM "Partners" WHERE "Id" = {partnerId} FOR UPDATE""", cancellationToken);
    }
}

/// <summary>
/// نظير <see cref="StockOperations"/>. PostgreSQL بيقفل الصفوف المعدَّلة بس وبيعيد تقييم الـWHERE بعد الانتظار، فما في
/// داعي لتلميحات فهارس. الإدخال بـON CONFLICT DO NOTHING لأنه خرق الفهرس الفريد هون بيفشّل المعاملة كلها.
/// </summary>
public sealed class PostgresStockOperations : IStockOperations
{
    private const string Target = """
        "ProductId" = @productId AND "BranchId" = @branchId
          AND "ProductBatchId" IS NOT DISTINCT FROM @batchId
          AND (@cross OR "BranchId" = @currentBranch)
        """;

    private const string Decrease = "UPDATE \"Stocks\" SET \"QuantityOnHand\" = \"QuantityOnHand\" - @q WHERE ";
    private const string Increase = "UPDATE \"Stocks\" SET \"QuantityOnHand\" = \"QuantityOnHand\" + @q WHERE ";

    private readonly AppDbContext _context;

    public PostgresStockOperations(AppDbContext context) => _context = context;

    public async Task<StockDecrementOutcome> TryDecreaseAsync(
        Guid productId, Guid branchId, Guid? productBatchId, decimal quantityBase, bool allowNegative, CancellationToken cancellationToken)
    {
        if (quantityBase <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantityBase), "كمية الخصم لازم تكون موجبة.");
        }

        var sufficient = Decrease + Target + " AND \"QuantityOnHand\" >= @q";
        if (await ExecuteAsync(sufficient, productId, branchId, productBatchId, quantityBase, cancellationToken) == 1)
        {
            return StockDecrementOutcome.Succeeded;
        }

        if (!allowNegative)
        {
            return StockDecrementOutcome.Failed;
        }

        // الصف موجود = خصم لو راح بالسالب؛ مش موجود = إدخال برصيد سالب (ولو سبقنا طلب تاني، نعيد الخصم).
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (await ExecuteAsync(Decrease + Target, productId, branchId, productBatchId, quantityBase, cancellationToken) == 1
                || await InsertIfMissingAsync(productId, branchId, productBatchId, -quantityBase, cancellationToken))
            {
                return StockDecrementOutcome.SucceededWentNegative;
            }
        }

        return StockDecrementOutcome.Failed;
    }

    public async Task IncreaseAsync(
        Guid productId, Guid branchId, Guid? productBatchId, decimal quantityBase, CancellationToken cancellationToken)
    {
        if (quantityBase <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantityBase), "كمية الزيادة لازم تكون موجبة.");
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (await ExecuteAsync(Increase + Target, productId, branchId, productBatchId, quantityBase, cancellationToken) == 1
                || await InsertIfMissingAsync(productId, branchId, productBatchId, quantityBase, cancellationToken))
            {
                return;
            }
        }

        throw new InvalidOperationException($"تعذّرت زيادة المخزون للصنف {productId} بالفرع {branchId} (الصف مش موجود ولا قابل للإنشاء).");
    }

    private Task<int> ExecuteAsync(
        string sql, Guid productId, Guid branchId, Guid? productBatchId, decimal quantity, CancellationToken cancellationToken)
    {
        var parameters = Parameters(productId, branchId, productBatchId, quantity);
        parameters.Add(new NpgsqlParameter("cross", _context.IsCrossBranchAccessAllowed));
        parameters.Add(Uuid("currentBranch", _context.CurrentBranchId));
        return _context.Database.ExecuteSqlRawAsync(sql, parameters, cancellationToken);
    }

    private async Task<bool> InsertIfMissingAsync(
        Guid productId, Guid branchId, Guid? productBatchId, decimal quantity, CancellationToken cancellationToken)
    {
        var parameters = Parameters(productId, branchId, productBatchId, quantity);
        parameters.Add(new NpgsqlParameter("id", Guid.NewGuid()));
        var rows = await _context.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Stocks" ("Id", "ProductId", "BranchId", "ProductBatchId", "QuantityOnHand")
            VALUES (@id, @productId, @branchId, @batchId, @q)
            ON CONFLICT DO NOTHING
            """, parameters, cancellationToken);
        return rows == 1;
    }

    private static List<object> Parameters(Guid productId, Guid branchId, Guid? productBatchId, decimal quantity) =>
    [
        new NpgsqlParameter("q", NpgsqlDbType.Numeric) { Value = quantity },
        new NpgsqlParameter("productId", productId),
        new NpgsqlParameter("branchId", branchId),
        Uuid("batchId", productBatchId)
    ];

    private static NpgsqlParameter Uuid(string name, Guid? value) =>
        new(name, NpgsqlDbType.Uuid) { Value = (object?)value ?? DBNull.Value };
}

/// <summary>نظير <see cref="SqlCatalogVersionService"/>.</summary>
public sealed class PostgresCatalogVersionService : ICatalogVersionService
{
    private const string VersionKey = "Catalog.Version";
    private readonly AppDbContext _context;

    public PostgresCatalogVersionService(AppDbContext context) => _context = context;

    public async Task<long> GetCurrentVersionAsync(CancellationToken cancellationToken)
    {
        var value = await _context.SystemSettings.AsNoTracking()
            .Where(s => s.Key == VersionKey)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(cancellationToken);

        return value is not null && long.TryParse(value, out var version) ? version : 0L;
    }

    public Task IncrementVersionAsync(CancellationToken cancellationToken) => IncrementVersionAndGetAsync(cancellationToken);

    public async Task<long> IncrementVersionAndGetAsync(CancellationToken cancellationToken)
    {
        var updated = await _context.Database.SqlQuery<long>($"""
            UPDATE "SystemSettings"
            SET "Value" = (CASE WHEN "Value" COLLATE "C" ~ '^[0-9]+$' THEN "Value"::bigint ELSE 0 END + 1)::text
            WHERE "Key" = {VersionKey}
            RETURNING "Value"::bigint AS "Value"
            """).ToListAsync(cancellationToken);

        if (updated.Count > 0)
        {
            return updated[0];
        }

        await _context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SystemSettings" ("Id", "Key", "Value", "Description", "CreatedAtUtc")
            VALUES (gen_random_uuid(), {VersionKey}, '1', 'Global catalog version counter.', timezone('utc', now()))
            """, cancellationToken);
        return 1L;
    }
}
