using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Domain.Inventory;
using SupermarketSystem.Domain.Purchasing;

namespace SupermarketSystem.Application.Common.Costing;

/// <summary>سطر شراء مستلم محوّل للوحدة الأساسية - أساس كل متوسط مرجّح للتكلفة.</summary>
public sealed class BasePurchaseLine
{
    public Guid ProductId { get; init; }
    public Guid BranchId { get; init; }
    public DateTime PurchasedAtUtc { get; init; }

    /// <summary>الكمية بالوحدة الأساسية (كمية السطر × معامل وحدة الشراء).</summary>
    public decimal BaseQuantity { get; init; }

    /// <summary>قيمة السطر (كمية × سعر وحدة الشراء) - نفس المبلغ بأي وحدة.</summary>
    public decimal TotalCost { get; init; }
}

/// <summary>
/// إصلاح (29/9/2026، انمسك باختبار "شهر كامل بالمحل"): كل حساب متوسط مرجّح كان ياخد كمية وسعر سطر الشراء كأنهم
/// بالحبة - شراء 4 كراتين × 8.000 كان يطلع "تكلفة الحبة 8.000" بدل 0.800، فكل بيعة من منتج انشرى بالكرتونة كانت
/// تسجّل تكلفة ×10 (كشف ربح بخسارة وهمية، قيمة مخزون منفوخة، وتوزيع أرباح شركاء غلط). هون المصدر الوحيد: الكمية
/// بتتحوّل للوحدة الأساسية، والتكلفة = مجموع قيم الأسطر ÷ مجموع الكميات الأساسية.
/// </summary>
public static class PurchaseCostBasis
{
    /// <summary>
    /// أسطر فواتير الشراء المستلمة (Received) بالوحدة الأساسية، لكل الفروع (بلا فلتر المستخدم): المستدعي بيحدد الفرع صراحة.
    /// قبل هيك الفلتر العام كان يقرّر، فنفس البيعة كانت تاخد تكلفة فرعها من الكاشير وتكلفة كل الفروع من الأدمن.
    /// </summary>
    public static IQueryable<BasePurchaseLine> ReceivedLines(IApplicationDbContext context) =>
        from item in context.PurchaseInvoiceItems.AsNoTracking()
        join invoice in context.PurchaseInvoices.IgnoreQueryFilters().AsNoTracking() on item.PurchaseInvoiceId equals invoice.Id
        join unit in context.ProductUnits.AsNoTracking() on item.ProductUnitId equals unit.Id
        where invoice.Status == PurchaseInvoiceStatus.Received
        select new BasePurchaseLine
        {
            ProductId = item.ProductId,
            BranchId = invoice.BranchId,
            PurchasedAtUtc = invoice.CreatedAtUtc,
            BaseQuantity = item.Quantity * unit.ConversionFactorToBase,
            TotalCost = item.Quantity * item.UnitCost
        };

    /// <summary>بضاعة (بلا دفعات) وصلت الفرع بنقل من فرع تاني، بتكلفتها لحظة الإرسال - داخلة بمتوسط الفرع زي الشراء.</summary>
    private static IQueryable<BasePurchaseLine> ReceivedTransferLines(IApplicationDbContext context) =>
        from item in context.StockTransferItems.AsNoTracking()
        join transfer in context.StockTransfers.IgnoreQueryFilters().AsNoTracking() on item.StockTransferId equals transfer.Id
        where transfer.Status == StockTransferStatus.Received && item.BatchNumber == null && item.BaseUnitCost != null
        select new BasePurchaseLine
        {
            ProductId = item.ProductId,
            BranchId = transfer.DestinationBranchId,
            PurchasedAtUtc = transfer.ReceivedAtUtc!.Value,
            BaseQuantity = item.QuantityBase,
            TotalCost = item.QuantityBase * item.BaseUnitCost!.Value
        };

    /// <summary>
    /// متوسط تكلفة الحبة (الوحدة الأساسية) لكل منتج <b>بهالفرع</b> بوقت معيّن (شامل أو حصري) = متوسط الموجود عالرف (ShelfCostEntry).
    /// صنف ما دخله شي من وقت هالطريقة (23/12/2026): متوسط مشترياته المستلمة + اللي وصله بالنقل لحد هالوقت.
    /// صنف ما إله أي شراء بالفرع بس إله بفرع تاني (نقل قديم بلا تكلفة محفوظة) = متوسط كل الفروع، أدق من التقدير من سعر البيع.
    /// منتج بلا أي شراء بأي فرع = مش موجود بالقاموس (تكلفة غير معروفة، مش صفر).
    /// </summary>
    public static async Task<Dictionary<Guid, decimal>> AverageBaseUnitCostsAsync(
        IApplicationDbContext context, Guid branchId, IReadOnlyCollection<Guid> productIds, DateTime untilUtc, bool inclusive,
        CancellationToken cancellationToken)
    {
        if (productIds.Count == 0)
        {
            return new Dictionary<Guid, decimal>();
        }

        var averages = await LoadAveragesAsync(context, productIds, untilUtc, inclusive, cancellationToken);
        return productIds.Distinct()
            .Select(id => (Id: id, Cost: averages.UnitCostOf(id, branchId)))
            .Where(x => x.Cost is not null)
            .ToDictionary(x => x.Id, x => x.Cost!.Value);
    }

    /// <summary>متوسطات كل (صنف، فرع) - productIds = null للكل (تقرير قيمة المخزون).</summary>
    public static async Task<BranchAverageCosts> LoadAveragesAsync(
        IApplicationDbContext context, IReadOnlyCollection<Guid>? productIds, DateTime untilUtc, bool inclusive,
        CancellationToken cancellationToken)
    {
        var totals = new Dictionary<(Guid ProductId, Guid BranchId), (decimal Quantity, decimal Cost)>();
        foreach (var source in new[] { ReceivedLines(context), ReceivedTransferLines(context) })
        {
            var lines = productIds is null ? source : source.Where(l => productIds.Contains(l.ProductId));
            lines = inclusive ? lines.Where(l => l.PurchasedAtUtc <= untilUtc) : lines.Where(l => l.PurchasedAtUtc < untilUtc);

            var rows = await lines
                .GroupBy(l => new { l.ProductId, l.BranchId })
                .Select(g => new { g.Key.ProductId, g.Key.BranchId, BaseQuantity = g.Sum(l => l.BaseQuantity), TotalCost = g.Sum(l => l.TotalCost) })
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                var current = totals.GetValueOrDefault((row.ProductId, row.BranchId));
                totals[(row.ProductId, row.BranchId)] = (current.Quantity + row.BaseQuantity, current.Cost + row.TotalCost);
            }
        }

        var shelfCosts = await LatestShelfCostsAsync(context, branchId: null, productIds, untilUtc, inclusive, cancellationToken);
        return new BranchAverageCosts(totals, shelfCosts.ToDictionary(e => (e.ProductId, e.BranchId), e => e.AverageUnitCost));
    }

    /// <summary>آخر متوسط رف لكل (صنف، فرع) لحد وقت معيّن - branchId/productIds = null للكل.</summary>
    internal static async Task<List<ShelfCostEntry>> LatestShelfCostsAsync(
        IApplicationDbContext context, Guid? branchId, IReadOnlyCollection<Guid>? productIds, DateTime untilUtc, bool inclusive,
        CancellationToken cancellationToken)
    {
        var entries = context.ShelfCostEntries.IgnoreQueryFilters().AsNoTracking();
        entries = productIds is null ? entries : entries.Where(e => productIds.Contains(e.ProductId));
        entries = branchId is { } branch ? entries.Where(e => e.BranchId == branch) : entries;
        entries = inclusive ? entries.Where(e => e.EffectiveAtUtc <= untilUtc) : entries.Where(e => e.EffectiveAtUtc < untilUtc);

        return await (
                from entry in entries
                join latest in entries.GroupBy(e => new { e.ProductId, e.BranchId })
                        .Select(g => new { g.Key.ProductId, g.Key.BranchId, EffectiveAtUtc = g.Max(e => e.EffectiveAtUtc) })
                    on new { entry.ProductId, entry.BranchId, entry.EffectiveAtUtc }
                    equals new { latest.ProductId, latest.BranchId, latest.EffectiveAtUtc }
                select entry)
            .ToListAsync(cancellationToken);
    }

    /// <summary>سعر وحدة شراء محوّل لتكلفة الحبة (لتكلفة الدفعة والمقارنات بين وحدات مختلفة).</summary>
    public static decimal ToBaseUnitCost(decimal purchaseUnitCost, decimal conversionFactorToBase) =>
        conversionFactorToBase > 0 ? purchaseUnitCost / conversionFactorToBase : purchaseUnitCost;
}

/// <summary>متوسط تكلفة الحبة لكل (صنف، فرع) - متوسط الرف لو موجود وإلا متوسط المشتريات، والاحتياط متوسط كل الفروع لصنف ما انشرى ولا انتقل بتكلفة لهالفرع.</summary>
public sealed class BranchAverageCosts
{
    private readonly Dictionary<(Guid ProductId, Guid BranchId), decimal> _byBranch;
    private readonly Dictionary<Guid, decimal> _allBranches;

    public BranchAverageCosts(
        IReadOnlyDictionary<(Guid ProductId, Guid BranchId), (decimal Quantity, decimal Cost)> totals,
        IReadOnlyDictionary<(Guid ProductId, Guid BranchId), decimal> shelfCosts)
    {
        _byBranch = totals.Where(t => t.Value.Quantity > 0).ToDictionary(t => t.Key, t => t.Value.Cost / t.Value.Quantity);
        _allBranches = totals.GroupBy(t => t.Key.ProductId)
            .Select(g => (g.Key, Quantity: g.Sum(t => t.Value.Quantity), Cost: g.Sum(t => t.Value.Cost)))
            .Where(t => t.Quantity > 0)
            .ToDictionary(t => t.Key, t => t.Cost / t.Quantity);
        foreach (var (key, cost) in shelfCosts)
        {
            _byBranch[key] = cost;
        }
    }

    public decimal? UnitCostOf(Guid productId, Guid branchId) =>
        _byBranch.TryGetValue((productId, branchId), out var branchCost) ? branchCost
            : _allBranches.TryGetValue(productId, out var averageCost) ? averageCost : null;
}
