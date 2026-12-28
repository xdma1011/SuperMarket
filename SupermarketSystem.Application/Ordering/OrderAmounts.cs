using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Promotions;
using SupermarketSystem.Domain.Ordering;
using SupermarketSystem.Domain.Sales;

namespace SupermarketSystem.Application.Ordering;

public sealed record OrderAmountLine(
    Guid OrderId, Guid BranchId, Guid ProductId, Guid ProductUnitId, decimal Quantity, decimal EstimatedUnitPrice);

/// <summary>Total قبل الكوبون (بعد عروض الكمية)؛ CouponDiscount صفر بلا كوبون.</summary>
public sealed record OrderAmount(decimal Total, decimal CouponDiscount);

/// <summary>
/// مبلغ الطلب زي ما رح تطلع فاتورته لو تسلّم هلق: سعر الفرع الحالي + عرض الكمية الشغّال + تقريب السطر + الكوبون - نفس حساب CompleteSale.
/// قبل هيك كل الشاشات كانت تجمع كمية × سعر بلا العروض: السائق يطلب 1.500 والفاتورة 1.000، والتسليم ينرفض "المدفوع أكبر".
/// </summary>
public static class OrderAmounts
{
    /// <summary>طلب مفتوح = المبلغ المتوقع هلق؛ مكتمل = مبلغ فاتورته الفعلي؛ مرفوض = التقديري وقت الطلب.</summary>
    public static async Task<Dictionary<Guid, OrderAmount>> LoadAsync(
        IApplicationDbContext context, IReadOnlyCollection<Guid> orderIds, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, OrderAmount>();
        if (orderIds.Count == 0)
        {
            return result;
        }

        var orders = await context.Orders.IgnoreQueryFilters().AsNoTracking()
            .Where(o => orderIds.Contains(o.Id))
            .Select(o => new
            {
                o.Id, o.BranchId, o.Status, o.ResultingSaleInvoiceId,
                Items = o.Items.Select(i => new { i.ProductId, i.ProductUnitId, i.Quantity, i.EstimatedUnitPrice }).ToList()
            })
            .ToListAsync(cancellationToken);

        var invoiceIds = orders.Where(o => o.ResultingSaleInvoiceId != null).Select(o => o.ResultingSaleInvoiceId!.Value).ToList();
        var invoices = await context.SaleInvoices.IgnoreQueryFilters().AsNoTracking()
            .Where(s => invoiceIds.Contains(s.Id))
            .Select(s => new { s.Id, s.TotalAmount, s.DiscountAmountSnapshot })
            .ToDictionaryAsync(s => s.Id, cancellationToken);

        var coupons = await (
                from r in context.CouponRedemptions.AsNoTracking()
                join c in context.Coupons.AsNoTracking() on r.CouponId equals c.Id
                where orderIds.Contains(r.OrderId) && r.Status == CouponRedemptionStatus.Reserved
                select new { r.OrderId, Coupon = c })
            .ToDictionaryAsync(x => x.OrderId, x => x.Coupon, cancellationToken);

        // مع السائق: المبلغ اللي طلع فيه، مش سعر هلق - هو قبضه من الزبون.
        var outside = await context.OrderDeliveries.IgnoreQueryFilters().AsNoTracking()
            .Where(d => orderIds.Contains(d.OrderId) && d.Status == OrderDeliveryStatus.Out)
            .ToDictionaryAsync(d => d.OrderId, d => new OrderAmount(d.GoodsTotal, d.CouponDiscount), cancellationToken);

        var open = orders.Where(o => o.Status is OrderStatus.Pending or OrderStatus.Accepted).ToList();
        var openTotals = await TotalsAsync(
            context,
            open.SelectMany(o => o.Items.Select(i =>
                new OrderAmountLine(o.Id, o.BranchId, i.ProductId, i.ProductUnitId, i.Quantity, i.EstimatedUnitPrice))).ToList(),
            nowUtc, cancellationToken);

        foreach (var order in orders)
        {
            if (order.ResultingSaleInvoiceId is { } invoiceId && invoices.TryGetValue(invoiceId, out var invoice))
            {
                result[order.Id] = new OrderAmount(invoice.TotalAmount + invoice.DiscountAmountSnapshot, invoice.DiscountAmountSnapshot);
                continue;
            }

            if (order.Status == OrderStatus.Accepted && outside.TryGetValue(order.Id, out var dispatched))
            {
                result[order.Id] = dispatched;
                continue;
            }

            var total = openTotals.TryGetValue(order.Id, out var openTotal)
                ? openTotal
                : order.Items.Sum(i => SaleInvoiceItem.LineTotalOf(i.Quantity, i.EstimatedUnitPrice, 0m, 0m));
            result[order.Id] = new OrderAmount(total, coupons.TryGetValue(order.Id, out var coupon) ? coupon.DiscountFor(total) : 0m);
        }

        return result;
    }

    /// <summary>مجموع كل طلب بأسعار وعروض هاللحظة. صنف بلا سعر بالفرع = سعره التقديري المحفوظ.</summary>
    public static async Task<Dictionary<Guid, decimal>> TotalsAsync(
        IApplicationDbContext context, IReadOnlyCollection<OrderAmountLine> lines, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (lines.Count == 0)
        {
            return new Dictionary<Guid, decimal>();
        }

        var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
        var branchIds = lines.Select(l => l.BranchId).Distinct().ToList();
        var unitIds = lines.Select(l => l.ProductUnitId).Distinct().ToList();

        // بلا فلتر الفرع: الزبون ما إله فرع. الفروع والأصناف محصورة بأسطر الطلبات نفسها.
        var prices = (await context.ProductBranches.IgnoreQueryFilters().AsNoTracking()
                .Where(pb => productIds.Contains(pb.ProductId) && branchIds.Contains(pb.BranchId))
                .Select(pb => new { pb.ProductId, pb.BranchId, pb.SellingPrice })
                .ToListAsync(cancellationToken))
            .ToDictionary(pb => (pb.ProductId, pb.BranchId), pb => pb.SellingPrice);
        var factors = await context.ProductUnits.AsNoTracking()
            .Where(u => unitIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.ConversionFactorToBase, cancellationToken);

        var promotions = await ActivePromotionsAsync(context, productIds, branchIds, nowUtc, cancellationToken);
        return lines.GroupBy(l => l.OrderId).ToDictionary(g => g.Key, g => g.Sum(line =>
        {
            var factor = factors.GetValueOrDefault(line.ProductUnitId, 1m);
            var hasPrice = prices.TryGetValue((line.ProductId, line.BranchId), out var basePrice);
            var saving = hasPrice && promotions.TryGetValue((line.ProductId, line.BranchId), out var promotion)
                ? PromotionPricingCalculator.Calculate(
                    line.Quantity * factor, basePrice, promotion.BundleQuantity, promotion.BundlePrice, promotion.MaxQuantityPerInvoice).PromotionAmount
                : 0m;
            return SaleInvoiceItem.LineTotalOf(line.Quantity, hasPrice ? basePrice * factor : line.EstimatedUnitPrice, 0m, saving);
        }));
    }

    public sealed record ActivePromotion(Guid PromotionId, int BundleQuantity, decimal BundlePrice, decimal? MaxQuantityPerInvoice);

    /// <summary>العرض الشغّال هلق لكل (صنف، فرع).</summary>
    public static async Task<Dictionary<(Guid ProductId, Guid BranchId), ActivePromotion>> ActivePromotionsAsync(
        IApplicationDbContext context, IReadOnlyCollection<Guid> productIds, IReadOnlyCollection<Guid> branchIds, DateTime nowUtc, CancellationToken cancellationToken)
    {
        // نفس اختيار CompleteSale: الأقدم إنشاءً لو في أكتر من عرض شغّال لنفس الصنف والفرع.
        return (await context.Promotions.IgnoreQueryFilters().AsNoTracking()
                .Where(p => productIds.Contains(p.ProductId) && p.StartAtUtc <= nowUtc && p.EndAtUtc >= nowUtc)
                .Join(context.PromotionBranches.IgnoreQueryFilters().AsNoTracking().Where(pb => branchIds.Contains(pb.BranchId) && pb.IsActive),
                    p => p.Id, pb => pb.PromotionId,
                    (p, pb) => new { Key = new { p.ProductId, pb.BranchId }, Value = new ActivePromotion(p.Id, p.BundleQuantity, p.BundlePrice, p.MaxQuantityPerInvoice), p.CreatedAtUtc })
                .OrderBy(x => x.CreatedAtUtc)
                .ToListAsync(cancellationToken))
            .GroupBy(x => (x.Key.ProductId, x.Key.BranchId))
            .ToDictionary(g => g.Key, g => g.First().Value);
    }
}
