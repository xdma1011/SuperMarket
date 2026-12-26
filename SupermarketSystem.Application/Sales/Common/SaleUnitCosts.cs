using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Costing;

namespace SupermarketSystem.Application.Sales.Common;

/// <summary>
/// تكلفة الوحدة الأساسية وقت البيع - نفس منطق UnitCostSnapshot بالضبط (راجع PROFIT ASSUMPTION
/// بـCompleteSaleHandler): منتج بدفعات = ProductBatch.UnitCost، غير هيك = متوسط مرجّح من مشتريات
/// هالفرع لحد هاللحظة (نفس الرقم لأي مستخدم). منتج بلا تاريخ شراء = غايب من القاموس (مش صفر).
/// مشترك بين البيع العادي وعرض سعر السحب بسعر التكلفة، عشان الرقمين ما يختلفوا أبدًا.
/// </summary>
public static class SaleUnitCosts
{
    public static async Task<(Dictionary<Guid, decimal> BatchCosts, Dictionary<Guid, decimal> AverageCosts)> LoadAsync(
        IApplicationDbContext context,
        Guid branchId,
        IReadOnlyCollection<(Guid ProductId, Guid? ProductBatchId)> lines,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var batchIds = lines.Where(l => l.ProductBatchId is not null)
            .Select(l => l.ProductBatchId!.Value).Distinct().ToList();
        var batchCosts = batchIds.Count == 0
            ? new Dictionary<Guid, decimal>()
            : await context.ProductBatches.AsNoTracking()
                .Where(b => batchIds.Contains(b.Id))
                .Select(b => new { b.Id, b.UnitCost })
                .ToDictionaryAsync(b => b.Id, b => b.UnitCost, cancellationToken);

        var nonBatchProductIds = lines.Where(l => l.ProductBatchId is null)
            .Select(l => l.ProductId).Distinct().ToList();
        // بالوحدة الأساسية (كرتونة = 10 حبات) - راجع PurchaseCostBasis.
        var averageCosts = await PurchaseCostBasis.AverageBaseUnitCostsAsync(
            context, branchId, nonBatchProductIds, nowUtc, inclusive: true, cancellationToken);

        return (batchCosts, averageCosts);
    }

    /// <summary>بضاعة راجعة للرف من سطور بيع (إرجاع/إلغاء) بتكلفتها وقت البيع. بلا دفعات بس، وسطر بلا تكلفة أو بتكلفة تقديرية
    /// ما بيغيّر المتوسط - إلا لو تصحّحت تكلفة صنفه لما وصلت بضاعته (correctedProducts، راجع NegativeStockCosts).</summary>
    public static List<(Guid ProductId, decimal Quantity, decimal UnitCost)> ReturnedToShelf(
        IEnumerable<Domain.Sales.SaleInvoiceItem> saleItems, IEnumerable<(Guid SaleItemId, Guid? BatchId, decimal Quantity, decimal QuantityBase)> returned,
        IReadOnlySet<Guid> correctedProducts)
    {
        var items = saleItems.ToDictionary(i => i.Id);
        var result = new List<(Guid, decimal, decimal)>();
        foreach (var line in returned.Where(r => r.BatchId is null))
        {
            var item = items[line.SaleItemId];
            if ((item.UnitCostSnapshot is not null && !item.IsCostEstimated) || correctedProducts.Contains(item.ProductId))
            {
                result.Add((item.ProductId, line.QuantityBase, (item.UnitCostSnapshot ?? 0m) * line.Quantity / line.QuantityBase));
            }
        }

        return result;
    }

    /// <summary>نفس <see cref="ReturnedToShelf"/> لأصناف الدفعات (لـBatchCostBlender.ApplyReturnsAsync).</summary>
    public static List<(Guid BatchId, decimal Quantity, decimal UnitCost)> ReturnedToBatches(
        IEnumerable<Domain.Sales.SaleInvoiceItem> saleItems, IEnumerable<(Guid SaleItemId, Guid? BatchId, decimal Quantity, decimal QuantityBase)> returned)
    {
        var items = saleItems.ToDictionary(i => i.Id);
        return returned
            .Where(r => r.BatchId is not null && items[r.SaleItemId] is { UnitCostSnapshot: not null, IsCostEstimated: false })
            .Select(r => (r.BatchId!.Value, r.QuantityBase, items[r.SaleItemId].UnitCostSnapshot!.Value * r.Quantity / r.QuantityBase))
            .ToList();
    }

    /// <summary>سعر السحب بسعر التكلفة لوحدة البيع - مقرّب لأقرب فلس (3 خانات) عشان المبلغ اللي بيندفع يطابق الفاتورة بالضبط.</summary>
    public static decimal AtCostUnitPrice(decimal baseUnitCost, decimal conversionFactorToBase, decimal markupPercent = 0m) =>
        Math.Round(baseUnitCost * conversionFactorToBase * (1 + markupPercent / 100m), 3, MidpointRounding.AwayFromZero);
}
