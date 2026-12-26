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
    /// <summary>أصغر فرق بيبين بعمود التكلفة (أربع خانات).</summary>
    private const decimal CostStep = 0.0001m;

    /// <summary>
    /// مرتجع/إلغاء بيعة من دفعة: بيرجع بتكلفته وقت البيع (اللي بتنشال من تكلفة المبيعات)، مش بتكلفة الدفعة الحالية - وإلا لو الدفعة انشرى
    /// عليها بسعر تاني بينهم، الفرق بيضيع من الربح أو بيطلع من العدم. نفس التكلفة (الحالة العادية) = بلا أي تعديل.
    /// </summary>
    public static async Task ApplyReturnsAsync(
        IApplicationDbContext context, IReadOnlyCollection<(Guid BatchId, decimal Quantity, decimal UnitCost)> returns, DateTime occurredAtUtc,
        CancellationToken cancellationToken)
    {
        var batchIds = returns.Select(r => r.BatchId).Distinct().ToList();
        if (batchIds.Count == 0)
        {
            return;
        }

        var current = await context.ProductBatches.AsNoTracking()
            .Where(b => batchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.UnitCost, cancellationToken);
        var changed = returns.Where(r => ChangesCost(current[r.BatchId], r.UnitCost)).Select(r => r.BatchId).ToHashSet();
        await ApplyAsync(context, returns.Where(r => changed.Contains(r.BatchId)).ToList(), occurredAtUtc, cancellationToken, isReturn: true);
    }

    internal static bool ChangesCost(decimal currentUnitCost, decimal returnedUnitCost) => Math.Abs(currentUnitCost - returnedUnitCost) >= CostStep;

    public static async Task ApplyAsync(
        IApplicationDbContext context, IReadOnlyCollection<(Guid BatchId, decimal Quantity, decimal UnitCost)> receipts, DateTime occurredAtUtc,
        CancellationToken cancellationToken, bool isReturn = false)
    {
        foreach (var batch in receipts.GroupBy(r => r.BatchId).OrderBy(g => g.Key))
        {
            var onHandAfter = await context.Stocks.AsNoTracking()
                .Where(s => s.ProductBatchId == batch.Key).SumAsync(s => (decimal?)s.QuantityOnHand, cancellationToken) ?? 0m;
            var stored = await context.ProductBatches.AsNoTracking()
                .Where(b => b.Id == batch.Key).Select(b => new { b.ProductId, b.BranchId, b.UnitCost }).FirstAsync(cancellationToken);
            var unitCost = stored.UnitCost;

            var onHand = onHandAfter - batch.Sum(r => r.Quantity);
            foreach (var receipt in batch)
            {
                if (onHand < 0)
                {
                    // نفس منطق ShelfCostRecorder: المرتجع بيغطّي كميته بس وما بيغيّر تكلفة الدفعة، والشراء بيعيد تسعير كل السالب.
                    NegativeStockCosts.Record(
                        context, stored.ProductId, stored.BranchId, batch.Key, occurredAtUtc, isReturn ? receipt.Quantity : -onHand, unitCost, receipt.UnitCost);
                }

                unitCost = onHand < 0 && isReturn ? unitCost : ProductBatch.BlendedCost(onHand, unitCost, receipt.Quantity, receipt.UnitCost);
                onHand += receipt.Quantity;
            }

            await context.ProductBatches.Where(b => b.Id == batch.Key)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.UnitCost, unitCost), cancellationToken);
        }
    }
}
