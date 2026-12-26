using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Domain.Inventory;

namespace SupermarketSystem.Application.Common.Costing;

/// <summary>
/// تكلفة دفعة استلمت بضاعة أكتر من مرة، بكل لحظة. ProductBatch.UnitCost هي التكلفة <b>الحالية</b> بس (BatchCostBlender بيكتب فوقها)،
/// فهون بنعيد نفس الحساب من حركات الدفعة واستلاماتها. دفعة باستلام واحد مش موجودة بالنتيجة: تكلفتها ما تغيّرت.
/// </summary>
internal static class BatchCostHistory
{
    internal sealed record Step(DateTime EffectiveAtUtc, decimal UnitCost);

    public static async Task<Dictionary<Guid, List<Step>>> LoadAsync(
        IApplicationDbContext context, IReadOnlyDictionary<Guid, decimal> currentUnitCosts, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, List<Step>>();
        var batchIds = currentUnitCosts.Keys.ToList();
        if (batchIds.Count == 0)
        {
            return result;
        }

        var receivedMoreThanOnce = await context.StockMovements.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.ProductBatchId != null && batchIds.Contains(m.ProductBatchId.Value)
                        && (m.MovementType == MovementType.PurchaseIn || m.MovementType == MovementType.TransferIn))
            .GroupBy(m => m.ProductBatchId!.Value)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToListAsync(cancellationToken);
        if (receivedMoreThanOnce.Count == 0)
        {
            return result;
        }

        var movements = await context.StockMovements.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.ProductBatchId != null && receivedMoreThanOnce.Contains(m.ProductBatchId.Value))
            .Select(m => new { BatchId = m.ProductBatchId!.Value, m.MovementType, m.QuantityBase, m.OccurredAtUtc, m.ReferenceId })
            .ToListAsync(cancellationToken);

        var purchaseCosts = await (
                from item in context.PurchaseInvoiceItems.AsNoTracking()
                join unit in context.ProductUnits.AsNoTracking() on item.ProductUnitId equals unit.Id
                where item.ProductBatchId != null && receivedMoreThanOnce.Contains(item.ProductBatchId.Value)
                select new { item.Id, item.UnitCost, unit.ConversionFactorToBase })
            .ToDictionaryAsync(i => i.Id, i => PurchaseCostBasis.ToBaseUnitCost(i.UnitCost, i.ConversionFactorToBase), cancellationToken);
        var transferCosts = await context.StockTransferItems.AsNoTracking()
            .Where(i => i.DestinationProductBatchId != null && receivedMoreThanOnce.Contains(i.DestinationProductBatchId.Value) && i.BaseUnitCost != null)
            .ToDictionaryAsync(i => i.Id, i => i.BaseUnitCost!.Value, cancellationToken);

        // المرتجع والإلغاء بيرجعوا بتكلفة سطر البيع الأصلي (BatchCostBlender.ApplyReturnsAsync).
        var saleCosts = await (
                from movement in context.StockMovements.IgnoreQueryFilters().AsNoTracking()
                where movement.ProductBatchId != null && receivedMoreThanOnce.Contains(movement.ProductBatchId.Value)
                      && (movement.MovementType == MovementType.ReturnIn || movement.MovementType == MovementType.VoidReversal)
                join item in context.SaleInvoiceItems.AsNoTracking() on movement.ReferenceId equals item.Id
                join unit in context.ProductUnits.AsNoTracking() on item.ProductUnitId equals unit.Id
                where item.UnitCostSnapshot != null && !item.IsCostEstimated
                select new { item.Id, UnitCost = item.UnitCostSnapshot!.Value, unit.ConversionFactorToBase })
            .Distinct()
            .ToDictionaryAsync(i => i.Id, i => i.UnitCost / i.ConversionFactorToBase, cancellationToken);

        foreach (var batch in movements.GroupBy(m => m.BatchId))
        {
            var steps = new List<Step>();
            var onHand = 0m;
            decimal? unitCost = null;
            foreach (var movement in batch.OrderBy(m => m.OccurredAtUtc).ThenBy(m => IsIncrease(m.MovementType) ? 0 : 1))
            {
                if (movement.MovementType is MovementType.PurchaseIn or MovementType.TransferIn)
                {
                    var known = movement.MovementType == MovementType.PurchaseIn
                        ? purchaseCosts.TryGetValue(movement.ReferenceId, out var cost)
                        : transferCosts.TryGetValue(movement.ReferenceId, out cost);
                    if (known)
                    {
                        // أول استلام = تكلفة الدفعة كما هي (بأربع خانات زي العمود)، وبعده نفس معادلة BatchCostBlender.
                        unitCost = unitCost is { } current
                            ? ProductBatch.BlendedCost(onHand, current, movement.QuantityBase, cost)
                            : Math.Round(cost, 4, MidpointRounding.AwayFromZero);
                        steps.Add(new Step(movement.OccurredAtUtc, unitCost.Value));
                    }
                }
                else if (movement.MovementType is MovementType.ReturnIn or MovementType.VoidReversal
                         && unitCost is { } batchCost && saleCosts.TryGetValue(movement.ReferenceId, out var soldAt)
                         && onHand >= 0 && BatchCostBlender.ChangesCost(batchCost, soldAt))
                {
                    unitCost = ProductBatch.BlendedCost(onHand, batchCost, movement.QuantityBase, soldAt);
                    steps.Add(new Step(movement.OccurredAtUtc, unitCost.Value));
                }

                onHand += IsIncrease(movement.MovementType) ? movement.QuantityBase : -movement.QuantityBase;
            }

            if (steps.Count > 0)
            {
                // آخر خطوة هي التكلفة المخزَّنة نفسها - المصدر الوحيد للموجود حاليًا.
                steps[^1] = steps[^1] with { UnitCost = currentUnitCosts[batch.Key] };
                result[batch.Key] = steps;
            }
        }

        return result;
    }

    public static decimal CostAt(List<Step> steps, DateTime occurredAtUtc) =>
        (steps.LastOrDefault(s => s.EffectiveAtUtc <= occurredAtUtc) ?? steps[0]).UnitCost;

    private static bool IsIncrease(MovementType type) => type is MovementType.PurchaseIn or MovementType.ReturnIn or MovementType.VoidReversal
        or MovementType.AdjustmentIn or MovementType.TransferIn or MovementType.StocktakeCorrectionIncrease;
}
