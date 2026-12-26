using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;

namespace SupermarketSystem.Application.Inventory;

/// <summary>
/// من أي دفعة بتطلع بضاعة التلف/الضيافة لصنف متتبَّع دفعات: الدفعة اللي حدّدها المستخدم، أو أقرب صلاحية أولًا على كذا دفعة لو لزم.
/// كانت الحركة تنخصم من رصيد "بلا دفعة": بيصير سالب، والدفعة المنتهية بتضل مبيّنة للبيع بكميتها الكاملة.
/// الكمية الزايدة عن كل الدفعات بتنحط على آخر دفعة (بتصير سالبة) - ما بنرفض (§1.6). صنف بلا دفعات = سطر واحد بلا دفعة، زي قبل.
/// </summary>
internal static class OutgoingBatchAllocation
{
    public static async Task<IReadOnlyList<(Guid? ProductBatchId, decimal Quantity)>> AllocateAsync(
        IApplicationDbContext context, Guid productId, Guid branchId, Guid? requestedBatchId, decimal quantityBase, CancellationToken cancellationToken)
    {
        if (requestedBatchId is not null)
        {
            return new[] { (requestedBatchId, quantityBase) };
        }

        var isBatchTracked = await context.Products.AsNoTracking()
            .Where(p => p.Id == productId).Select(p => p.IsBatchTracked).FirstOrDefaultAsync(cancellationToken);
        if (!isBatchTracked)
        {
            return new[] { ((Guid?)null, quantityBase) };
        }

        var batches = await (
            from batch in context.ProductBatches.AsNoTracking()
            where batch.ProductId == productId && batch.BranchId == branchId
            join stock in context.Stocks.AsNoTracking() on batch.Id equals stock.ProductBatchId into stocks
            from stock in stocks.DefaultIfEmpty()
            orderby batch.ExpiryDate ?? DateOnly.MaxValue, batch.CreatedAtUtc
            select new { batch.Id, OnHand = stock == null ? 0m : stock.QuantityOnHand })
            .ToListAsync(cancellationToken);
        if (batches.Count == 0)
        {
            return new[] { ((Guid?)null, quantityBase) };
        }

        var allocation = new Dictionary<Guid, decimal>();
        var remaining = quantityBase;
        foreach (var batch in batches.Where(b => b.OnHand > 0))
        {
            if (remaining <= 0)
            {
                break;
            }

            var take = Math.Min(remaining, batch.OnHand);
            allocation[batch.Id] = take;
            remaining -= take;
        }

        if (remaining > 0)
        {
            var overflowBatchId = allocation.Count > 0 ? allocation.Keys.Last() : batches[^1].Id;
            allocation[overflowBatchId] = allocation.GetValueOrDefault(overflowBatchId) + remaining;
        }

        // ترتيب القفل نفس البيع (دفعة تصاعدي) - غير هيك بيعة متزامنة بتعلق معها (deadlock).
        return allocation.OrderBy(a => a.Key).Select(a => ((Guid?)a.Key, a.Value)).ToList();
    }

    /// <summary>الدفعة المحدَّدة لازم تكون لنفس الصنف ونفس الفرع.</summary>
    public static Task<bool> BatchBelongsAsync(
        IApplicationDbContext context, Guid batchId, Guid productId, Guid branchId, CancellationToken cancellationToken) =>
        context.ProductBatches.AsNoTracking()
            .AnyAsync(b => b.Id == batchId && b.ProductId == productId && b.BranchId == branchId, cancellationToken);
}
