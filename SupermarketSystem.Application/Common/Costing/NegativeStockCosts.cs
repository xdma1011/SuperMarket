using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Domain.Inventory;
using SupermarketSystem.Domain.Sales;

namespace SupermarketSystem.Application.Common.Costing;

/// <summary>
/// تصحيح تكلفة اللي انباع بالسالب. بضاعة جديدة على رصيد سالب بتعيد تسعير كل السالب بتكلفتها، فالتصحيح = السالب كله × فرق السعر؛ ولو ضل سالب،
/// الاستلام اللي بعده بيكمّل من التكلفة الجديدة. النتيجة: كل حبة انباعت بتنحسب بالآخر بتكلفة الفاتورة اللي غطّتها.
/// </summary>
internal static class NegativeStockCosts
{
    public static void Record(
        IApplicationDbContext context, Guid productId, Guid branchId, Guid? productBatchId, DateTime occurredAtUtc,
        decimal quantity, decimal recordedUnitCost, decimal actualUnitCost)
    {
        var correction = new NegativeStockCostCorrection(productId, branchId, productBatchId, occurredAtUtc, quantity, recordedUnitCost, actualUnitCost);
        if (correction.Amount != 0)
        {
            context.NegativeStockCostCorrections.Add(correction);
        }
    }

    /// <summary>
    /// أول شراء لصنف انباع قبله (ما كان إله تكلفة): بيعاته مسجّلة بتكلفة تقديرية، أو بلا تكلفة لو التقدير مطفي. بيرجّع كميتها ومتوسط اللي
    /// انسجّل عليها، والتلف والجرد والضيافة مش معها لأنها بتتسعّر لحالها من أول تكلفة (MovementUnitCosts).
    /// </summary>
    public static async Task<(decimal Quantity, decimal UnitCost)> UncostedSalesAsync(
        IApplicationDbContext context, Guid productId, Guid branchId, CancellationToken cancellationToken)
    {
        var lines = await (
                from item in context.SaleInvoiceItems.AsNoTracking()
                join invoice in context.SaleInvoices.IgnoreQueryFilters().AsNoTracking() on item.SaleInvoiceId equals invoice.Id
                join unit in context.ProductUnits.AsNoTracking() on item.ProductUnitId equals unit.Id
                where item.ProductId == productId && invoice.BranchId == branchId && invoice.Status != SaleInvoiceStatus.Voided
                      && (item.IsCostEstimated || item.UnitCostSnapshot == null) && item.Quantity > item.QuantityReturned
                select new { Quantity = item.Quantity - item.QuantityReturned, unit.ConversionFactorToBase, UnitCost = item.UnitCostSnapshot ?? 0m })
            .ToListAsync(cancellationToken);

        var quantity = lines.Sum(l => l.Quantity * l.ConversionFactorToBase);
        return quantity > 0 ? (quantity, lines.Sum(l => l.Quantity * l.UnitCost) / quantity) : (0m, 0m);
    }

    /// <summary>أصناف تصحّحت تكلفتها: مرتجع بيعاتها المقدّرة لازم يرجع بنفس التقدير اللي انصحّح عليه، وإلا التصحيح بيضل بلا مقابل.</summary>
    public static async Task<HashSet<Guid>> CorrectedProductsAsync(
        IApplicationDbContext context, Guid branchId, IEnumerable<SaleInvoiceItem> saleItems, CancellationToken cancellationToken)
    {
        var uncosted = saleItems.Where(i => i.IsCostEstimated || i.UnitCostSnapshot is null).Select(i => i.ProductId).Distinct().ToList();
        return uncosted.Count == 0
            ? new HashSet<Guid>()
            : (await context.NegativeStockCostCorrections.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.BranchId == branchId && uncosted.Contains(c.ProductId))
                .Select(c => c.ProductId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
    }
}
