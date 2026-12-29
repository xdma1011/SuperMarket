using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Pagination;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Domain.Catalog;

namespace SupermarketSystem.Application.Catalog.GetPublicCatalog;

public sealed record GetPublicCatalogQuery(Guid BranchId, Guid? CategoryId, PagedRequest Paging);

/// <summary>
/// ActivePromotion* بلا null = فيه عرض كمية شغّال الآن بهذا الفرع لهذا
/// المنتج (راجع Promotion.cs) - العرض يُطبَّق فقط لما الزبون يطلب
/// بالوحدة الأساسية (نفس PROMOTION ASSUMPTION بـCompleteSaleCommand)،
/// وهذا الكتالوج أصلًا Base-unit-centric بالكامل فمافي حاجة لأي شرط
/// إضافي هون. السعر النهائي الفعلي وقت الطلب يُحسب سيرفر-سايد دايمًا
/// (§3.6) - هاي الحقول للعرض فقط، لا حجز سعر.
/// </summary>
public sealed record PublicCatalogItemDto(
    Guid ProductId, string Name, string? Description, string CategoryName,
    decimal Price, string? PrimaryImageUrl, Guid BaseUnitId, string BaseUnitName,
    string? ActivePromotionTitle, int? ActivePromotionBundleQuantity, decimal? ActivePromotionBundlePrice);

/// <summary>
/// كتالوج تصفّح عام لتطبيق الزبائن - بلا تحقق هوية (تصفّح لا يحتاج
/// تسجيل دخول، راجع GetPublicBranchesHandler لنفس المبدأ). يطبّق قاعدة
/// "إخفاء المخزون القليل" (راجع نقاش صاحب المشروع وOrderingPolicyKeys):
/// منتج بمخزون أقل من الحد الأدنى المناسب لفئته السعرية ما يظهر أصلًا،
/// لتفادي زبون يطلب صنف والكمية الفعلية تخلص قبل ما توصل الفاتورة
/// الحقيقية للكاشير.
/// </summary>
public sealed class GetPublicCatalogHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ISettingsProvider _settingsProvider;
    private readonly IDateTimeProvider _dateTimeProvider;

    public GetPublicCatalogHandler(IApplicationDbContext context, ISettingsProvider settingsProvider, IDateTimeProvider dateTimeProvider)
    {
        _context = context;
        _settingsProvider = settingsProvider;
        _dateTimeProvider = dateTimeProvider;
    }

    public async Task<PagedResult<PublicCatalogItemDto>> HandleAsync(GetPublicCatalogQuery query, CancellationToken cancellationToken)
    {
        var paging = query.Paging.Normalized();

        var highPriceThreshold = await _settingsProvider.GetDecimalAsync(OrderingPolicyKeys.VisibilityHighPriceThreshold, 1.0m, cancellationToken);
        var lowPriceThreshold = await _settingsProvider.GetDecimalAsync(OrderingPolicyKeys.VisibilityLowPriceThreshold, 0.5m, cancellationToken);
        var minStockHigh = await _settingsProvider.GetDecimalAsync(OrderingPolicyKeys.MinVisibleStockHighPrice, 7m, cancellationToken);
        var minStockMid = await _settingsProvider.GetDecimalAsync(OrderingPolicyKeys.MinVisibleStockMidPrice, 5m, cancellationToken);
        var minStockLow = await _settingsProvider.GetDecimalAsync(OrderingPolicyKeys.MinVisibleStockLowPrice, 30m, cancellationToken);

        // IgnoreQueryFilters على ProductBranches: هذا endpoint عام بالكامل
        // (AllowAnonymous - راجع PublicCatalogEndpoints) لتصفّح الزبون *قبل*
        // ما يسجّل دخول، فبلا أي HttpContext.User مصادَق، ICurrentUserContext.BranchId
        // بيرجع null دايمًا - والمرشِّح العام للفروع (AppDbContext.SetBranchFilter:
        // isCrossBranchAccessAllowed || BranchId == currentBranchId) بيتحوّل
        // لـ"BranchId == null" اللي ما بتطابق أي صف حقيقي أبدًا. كان هذا خطأ
        // حقيقي بالإنتاج: كتالوج الزبائن العام كان يرجّع صفر منتجات دائمًا
        // بغض النظر عن المخزون الفعلي. الأمان هون مش بحاجة المرشِّح العام
        // أصلًا - الفلترة الحقيقية بـquery.BranchId الصريح تحت مباشرة.
        var productsQuery =
            from product in _context.Products.AsNoTracking()
            join branch in _context.ProductBranches.AsNoTracking().IgnoreQueryFilters() on product.Id equals branch.ProductId
            join category in _context.ProductCategories.AsNoTracking() on product.CategoryId equals category.Id
            where !product.IsDeleted && product.Status == ProductStatus.Active
                  && branch.BranchId == query.BranchId && branch.IsAvailableForSale
            select new { Product = product, Branch = branch, CategoryName = category.Name };

        if (query.CategoryId is { } categoryId)
        {
            productsQuery = productsQuery.Where(x => x.Product.CategoryId == categoryId);
        }

        if (!string.IsNullOrWhiteSpace(paging.Search))
        {
            var pattern = $"%{paging.Search.Trim()}%";
            productsQuery = productsQuery.Where(x => EF.Functions.Like(x.Product.Name, pattern));
        }

        // مجموع الرصيد مرة وحدة لكل الأصناف وبعدها ربط، مش استعلام لكل صنف (وكان بيتكرر بكل شرط ظهور).
        // نفس سبب IgnoreQueryFilters فوق - Stock كيان Branch-owned كمان.
        var stockTotals = _context.Stocks.AsNoTracking().IgnoreQueryFilters()
            .Where(s => s.BranchId == query.BranchId)
            .GroupBy(s => s.ProductId)
            .Select(g => new { ProductId = g.Key, OnHand = g.Sum(s => s.QuantityOnHand) });
        var withStock =
            from x in productsQuery
            join s in stockTotals on x.Product.Id equals s.ProductId into stock
            from s in stock.DefaultIfEmpty()
            select new { x.Product, x.Branch, x.CategoryName, StockOnHand = (decimal?)s.OnHand ?? 0 };

        var visible = withStock.Where(x =>
            x.Branch.SellingPrice > highPriceThreshold ? x.StockOnHand >= minStockHigh :
            x.Branch.SellingPrice >= lowPriceThreshold ? x.StockOnHand >= minStockMid :
            x.StockOnHand >= minStockLow);

        var totalCount = await visible.CountAsync(cancellationToken);

        var page = paging.IsDescending
            ? visible.OrderByDescending(x => x.Product.Name)
            : visible.OrderBy(x => x.Product.Name);

        var pageResults = await page
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .Select(x => new
            {
                x.Product.Id,
                x.Product.Name,
                x.Product.Description,
                x.CategoryName,
                x.Branch.SellingPrice,
                PrimaryImageUrl = x.Product.Images.Where(i => i.IsPrimary).Select(i => i.Url).FirstOrDefault(),
                BaseUnit = x.Product.Units.Where(u => u.IsBaseUnit).Select(u => new { u.Id, u.UnitName }).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        var pageProductIds = pageResults.Select(x => x.Id).ToList();
        var nowUtc = _dateTimeProvider.UtcNow;

        // نفس منطق CompleteSaleCommand بالضبط (راجع PROMOTION ASSUMPTION
        // هناك) - IgnoreQueryFilters على PromotionBranches لنفس سبب باقي
        // هذا الاستعلام: تصفّح عام بلا مصادقة، بلا HttpContext.User، فمرشِّح
        // الفرع العام بيرجّع صفر دايمًا بدونه.
        var activePromotionByProduct = await _context.Promotions.AsNoTracking()
            .Where(p => pageProductIds.Contains(p.ProductId) && p.StartAtUtc <= nowUtc && p.EndAtUtc >= nowUtc)
            .Join(_context.PromotionBranches.AsNoTracking().IgnoreQueryFilters()
                    .Where(pb => pb.BranchId == query.BranchId && pb.IsActive),
                p => p.Id, pb => pb.PromotionId,
                (p, pb) => new { p.ProductId, p.Title, p.BundleQuantity, p.BundlePrice, p.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        var promotionByProduct = activePromotionByProduct
            .GroupBy(x => x.ProductId)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.CreatedAtUtc).First());

        var items = pageResults
            .Select(x =>
            {
                promotionByProduct.TryGetValue(x.Id, out var promo);
                return new PublicCatalogItemDto(
                    x.Id, x.Name, x.Description, x.CategoryName, x.SellingPrice, x.PrimaryImageUrl,
                    x.BaseUnit?.Id ?? Guid.Empty, x.BaseUnit?.UnitName ?? "",
                    promo?.Title, promo?.BundleQuantity, promo?.BundlePrice);
            })
            .ToList();

        return new PagedResult<PublicCatalogItemDto>(items, totalCount, paging.PageNumber, paging.PageSize);
    }
}
