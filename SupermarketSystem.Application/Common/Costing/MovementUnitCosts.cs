using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;

namespace SupermarketSystem.Application.Common.Costing;

/// <summary>
/// تكلفة الحبة لحركات مخزون بفترة (تلف، ضيافة، فروقات جرد) - مصدر وحيد لكشف الربح الشهري وملخّص الضيافة
/// (30/9/2026)، عشان الرقمين يطلعوا نفس الشي دايمًا: حركة من دفعة = تكلفة الدفعة <b>لحظة الحركة</b> (BatchCostHistory)؛ غيرها = متوسط الرف
/// <b>لحظة الحركة</b> (ShelfCostEntry)، وحركة قبل أول سطر رف = متوسط المشتريات قبله، وإلا أول تكلفة انعرفت بالفترة. منتج بلا تاريخ شراء: لو فيه هامش تقديري (27/10/2026، EstimatedCost) = تكلفة تقديرية
/// من سعر بيعه الحالي بالفرع ومعلَّمة (IsEstimated)؛ بدونه (هامش 0 أو بلا سعر) null = بيتستبعد صراحة، مش بتكلفة صفر.
/// </summary>
public static class MovementUnitCosts
{
    public sealed record Resolver(Func<Guid, Guid?, DateTime, decimal?> UnitCostOf, Func<Guid, Guid?, bool> IsEstimated);

    public static async Task<Func<Guid, Guid?, DateTime, decimal?>> LoadAsync(
        IApplicationDbContext context, IReadOnlyCollection<(Guid ProductId, Guid? ProductBatchId, DateTime OccurredAtUtc)> movements,
        DateTime periodEndUtc, CancellationToken cancellationToken,
        Guid branchId, decimal estimatedMarginPercent = 0m) =>
        (await LoadWithEstimatesAsync(context, movements, periodEndUtc, cancellationToken, branchId, estimatedMarginPercent)).UnitCostOf;

    public static async Task<Resolver> LoadWithEstimatesAsync(
        IApplicationDbContext context, IReadOnlyCollection<(Guid ProductId, Guid? ProductBatchId, DateTime OccurredAtUtc)> movements,
        DateTime periodEndUtc, CancellationToken cancellationToken,
        Guid branchId, decimal estimatedMarginPercent = 0m)
    {
        var batchIds = movements.Where(m => m.ProductBatchId is not null).Select(m => m.ProductBatchId!.Value).Distinct().ToList();
        var batchUnitCosts = batchIds.Count == 0
            ? new Dictionary<Guid, decimal>()
            : await context.ProductBatches.AsNoTracking()
                .Where(b => batchIds.Contains(b.Id))
                .Select(b => new { b.Id, b.UnitCost })
                .ToDictionaryAsync(b => b.Id, b => b.UnitCost, cancellationToken);

        // دفعة استلمت أكتر من مرة: تكلفتها الحالية متوسط كل الاستلامات، فاستلام جديد كان يغيّر خسارة تلف قديم (وكشف شهر نزل).
        var batchCostHistories = await BatchCostHistory.LoadAsync(context, batchUnitCosts, cancellationToken);

        var nonBatchProductIds = movements.Where(m => m.ProductBatchId is null).Select(m => m.ProductId).Distinct().ToList();
        var weightedAverageCosts = await PurchaseCostBasis.AverageBaseUnitCostsAsync(
            context, branchId, nonBatchProductIds, periodEndUtc, inclusive: false, cancellationToken);
        var shelfCosts = (await context.ShelfCostEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(e => e.BranchId == branchId && nonBatchProductIds.Contains(e.ProductId) && e.EffectiveAtUtc < periodEndUtc)
                .OrderBy(e => e.EffectiveAtUtc)
                .ToListAsync(cancellationToken))
            .GroupBy(e => e.ProductId)
            .ToDictionary(g => g.Key, g => g.ToList());
        // صنف أول استلام إله (من وقت متوسط الرف) صار بنص الفترة: حركاته قبله بمتوسط مشترياته لحد وقتها، مش بسعر الشراء الجديد.
        var beforeFirstEntry = new Dictionary<Guid, decimal>();
        foreach (var productId in movements
                     .Where(m => m.ProductBatchId is null && shelfCosts.TryGetValue(m.ProductId, out var entries) && m.OccurredAtUtc < entries[0].EffectiveAtUtc)
                     .Select(m => m.ProductId).Distinct())
        {
            var earlier = await PurchaseCostBasis.AverageBaseUnitCostsAsync(
                context, branchId, new[] { productId }, shelfCosts[productId][0].EffectiveAtUtc, inclusive: false, cancellationToken);
            beforeFirstEntry[productId] = earlier.TryGetValue(productId, out var cost) ? cost : shelfCosts[productId][0].AverageUnitCost;
        }

        decimal? AverageAt(Guid productId, DateTime occurredAtUtc)
        {
            if (shelfCosts.TryGetValue(productId, out var entries))
            {
                return entries.LastOrDefault(e => e.EffectiveAtUtc <= occurredAtUtc)?.AverageUnitCost
                    ?? beforeFirstEntry.GetValueOrDefault(productId, entries[0].AverageUnitCost);
            }

            return weightedAverageCosts.TryGetValue(productId, out var average) ? average : null;
        }

        // تقدير للأصناف (غير الدفعات) بلا متوسط مرجّح فقط، من سعر بيعها الحالي بالفرع - رقم محسوب لحظيًا زي باقي هالحركات، مش مجمَّد.
        var estimatedCosts = new Dictionary<Guid, decimal>();
        var margin = EstimatedCost.Normalize(estimatedMarginPercent);
        if (margin > 0)
        {
            var uncostedProductIds = nonBatchProductIds.Where(id => !weightedAverageCosts.ContainsKey(id)).ToList();
            if (uncostedProductIds.Count > 0)
            {
                var prices = await context.ProductBranches.IgnoreQueryFilters().AsNoTracking()
                    .Where(pb => pb.BranchId == branchId && uncostedProductIds.Contains(pb.ProductId))
                    .Select(pb => new { pb.ProductId, pb.SellingPrice })
                    .ToListAsync(cancellationToken);
                foreach (var price in prices)
                {
                    if (EstimatedCost.FromSellingPrice(price.SellingPrice, margin) is { } estimated)
                    {
                        estimatedCosts[price.ProductId] = estimated;
                    }
                }
            }
        }

        return new Resolver(
            (productId, batchId, occurredAtUtc) => batchId is { } id
                ? (batchCostHistories.TryGetValue(id, out var history) ? BatchCostHistory.CostAt(history, occurredAtUtc)
                    : batchUnitCosts.TryGetValue(id, out var batchCost) ? batchCost : null)
                : (AverageAt(productId, occurredAtUtc) is { } avgCost ? avgCost
                    : estimatedCosts.TryGetValue(productId, out var estimatedCost) ? estimatedCost : null),
            (productId, batchId) => batchId is null
                && !weightedAverageCosts.ContainsKey(productId) && estimatedCosts.ContainsKey(productId));
    }
}
