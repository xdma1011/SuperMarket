using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Domain.Inventory;

namespace SupermarketSystem.Application.Common.Costing;

/// <summary>
/// تكلفة دفعة موجودة بعد استلام كمية جديدة عليها. بيُستدعى جوّا المعاملة <b>بعد</b> زيادة المخزون: صف الرصيد مقفول لآخر المعاملة،
/// فاستلامين بنفس اللحظة لنفس الدفعة كل واحد بيشوف نتيجة اللي قبله (كان التاني يكتب فوق تكلفة الأول).
/// </summary>
public static class BatchCostBlender
{
    public static async Task ApplyAsync(
        IApplicationDbContext context, IReadOnlyCollection<(Guid BatchId, decimal Quantity, decimal UnitCost)> receipts, CancellationToken cancellationToken)
    {
        foreach (var batch in receipts.GroupBy(r => r.BatchId).OrderBy(g => g.Key))
        {
            var onHandAfter = await context.Stocks.AsNoTracking()
                .Where(s => s.ProductBatchId == batch.Key).SumAsync(s => (decimal?)s.QuantityOnHand, cancellationToken) ?? 0m;
            var unitCost = await context.ProductBatches.AsNoTracking()
                .Where(b => b.Id == batch.Key).Select(b => b.UnitCost).FirstAsync(cancellationToken);

            var onHand = onHandAfter - batch.Sum(r => r.Quantity);
            foreach (var receipt in batch)
            {
                unitCost = ProductBatch.BlendedCost(onHand, unitCost, receipt.Quantity, receipt.UnitCost);
                onHand += receipt.Quantity;
            }

            await context.ProductBatches.Where(b => b.Id == batch.Key)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.UnitCost, unitCost), cancellationToken);
        }
    }
}
