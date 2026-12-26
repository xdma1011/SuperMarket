using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Domain.Inventory;

namespace SupermarketSystem.Application.Common.Costing;

/// <summary>
/// بضاعة (بلا دفعات) دخلت الرف بتكلفتها = متوسط جديد للموجود. بيُستدعى جوّا المعاملة <b>بعد</b> زيادة المخزون (صف الرصيد مقفول لآخر
/// المعاملة، نفس BatchCostBlender) و<b>قبل</b> حفظ الفاتورة/النقل، والحفظ على المستدعي.
/// </summary>
public static class ShelfCostRecorder
{
    public static async Task ApplyAsync(
        IApplicationDbContext context, Guid branchId, IReadOnlyCollection<(Guid ProductId, decimal Quantity, decimal UnitCost)> receipts,
        DateTime occurredAtUtc, CancellationToken cancellationToken, bool isReturn = false)
    {
        if (receipts.Count == 0)
        {
            return;
        }

        var productIds = receipts.Select(r => r.ProductId).Distinct().ToList();
        // أول استلام بعد هالتحديث لصنف قديم: الموجود بمتوسط مشترياته لحد هلأ.
        var averages = await PurchaseCostBasis.AverageBaseUnitCostsAsync(
            context, branchId, productIds, DateTime.MaxValue, inclusive: true, cancellationToken);
        var onHandAfter = await context.Stocks.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.BranchId == branchId && s.ProductBatchId == null && productIds.Contains(s.ProductId))
            .ToDictionaryAsync(s => s.ProductId, s => s.QuantityOnHand, cancellationToken);
        var lastEntries = (await PurchaseCostBasis.LatestShelfCostsAsync(
                context, branchId, productIds, DateTime.MaxValue, inclusive: true, cancellationToken))
            .ToDictionary(e => e.ProductId);

        foreach (var product in receipts.GroupBy(r => r.ProductId))
        {
            var onHand = onHandAfter.GetValueOrDefault(product.Key) - product.Sum(r => r.Quantity);
            decimal? average = averages.TryGetValue(product.Key, out var known) ? known : null;
            foreach (var receipt in product)
            {
                if (onHand < 0 && isReturn && average is { } keptAverage)
                {
                    // مرتجع على رصيد سالب: بيغطّي حبة من السالب، ما بيعيد تسعير الباقي بتكلفة بيعة قديمة.
                    NegativeStockCosts.Record(context, product.Key, branchId, null, occurredAtUtc, receipt.Quantity, keptAverage, receipt.UnitCost);
                }
                else
                {
                    if (onHand < 0)
                    {
                        var (soldQuantity, recordedCost) = average is { } recorded
                            ? (-onHand, recorded)
                            : await NegativeStockCosts.UncostedSalesAsync(context, product.Key, branchId, cancellationToken);
                        var quantity = Math.Min(-onHand, soldQuantity);
                        if (quantity > 0)
                        {
                            NegativeStockCosts.Record(context, product.Key, branchId, null, occurredAtUtc, quantity, recordedCost, receipt.UnitCost);
                        }
                    }

                    average = ShelfCostEntry.Blend(onHand, average, receipt.Quantity, receipt.UnitCost);
                }

                onHand += receipt.Quantity;
            }

            // استلام تاني بنفس اللحظة (أو سبقه واحد أخد القفل قبله): بيتحدّث نفس السطر، فآخر سطر دايمًا هو متوسط الرف الحالي.
            if (lastEntries.TryGetValue(product.Key, out var last) && last.EffectiveAtUtc >= occurredAtUtc)
            {
                await context.ShelfCostEntries.IgnoreQueryFilters().Where(e => e.Id == last.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(e => e.AverageUnitCost, average!.Value), cancellationToken);
            }
            else
            {
                context.ShelfCostEntries.Add(new ShelfCostEntry(product.Key, branchId, occurredAtUtc, average!.Value));
            }
        }
    }
}
