using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.System.GetAdminSettings;
using SupermarketSystem.Domain.Identity;
using SupermarketSystem.Domain.Ordering;

namespace SupermarketSystem.Application.Search;

/// <param name="Documents">true = الفواتير والمستندات (بوكسها لحالها)، false = كل الباقي (أصناف، زبائن، موردين، موظفين، إعدادات...).</param>
public sealed record GlobalSearchQuery(string? Text, bool Documents);

/// <param name="Link">مسار صفحة لوحة الإدارة، جاهز.</param>
public sealed record SearchHitDto(
    string Type, string TypeLabel, Guid? Id, string Title, string? Subtitle, string Link, decimal? Amount = null, DateTime? AtUtc = null);

public sealed record GlobalSearchResponse(IReadOnlyList<SearchHitDto> Hits);

/// <summary>
/// فهرس البحث العام (23/12/2026). كل قسم بنفس صلاحية صفحته - اللي ما بيقدر يفتح الصفحة ما بيشوف نتائجها، وفلتر الفروع شغّال زي باقي النظام.
/// البحث بيتجاهل فرق الهمزة والتاء المربوطة والألف المقصورة (ارز = أرز)، واللي بيبلّش بالنص بيطلع أول.
/// </summary>
public sealed class GlobalSearchHandler
{
    private const int PerSection = 6;

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IPermissionChecker _permissions;

    public GlobalSearchHandler(IApplicationDbContext context, ICurrentUserContext currentUser, IPermissionChecker permissions)
    {
        _context = context;
        _currentUser = currentUser;
        _permissions = permissions;
    }

    public async Task<GlobalSearchResponse> HandleAsync(GlobalSearchQuery query, CancellationToken cancellationToken)
    {
        var text = Normalize(query.Text);
        if (text.Length < 2 || _currentUser.UserId is not { } userId)
        {
            return new GlobalSearchResponse([]);
        }

        var like = $"%{text}%";
        var starts = $"{text}%";
        var hits = new List<SearchHitDto>();
        Task<bool> Can(string permission) => _permissions.HasPermissionAsync(userId, permission, cancellationToken);

        if (query.Documents)
        {
            await SearchDocumentsAsync(hits, like, Can, cancellationToken);
        }
        else
        {
            await SearchRecordsAsync(hits, text, like, starts, Can, cancellationToken);
        }

        return new GlobalSearchResponse(hits);
    }

    private async Task SearchRecordsAsync(
        List<SearchHitDto> hits, string text, string like, string starts, Func<string, Task<bool>> can, CancellationToken cancellationToken)
    {
        if (await can(PermissionCodes.CatalogManage))
        {
            // UNION مش OR - راجع GetProductsHandler.
            var matching = _context.Products.Where(p => EF.Functions.Like(p.Name.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي"), like)).Select(p => p.Id)
                .Union(_context.ProductBarcodes.Where(b => EF.Functions.Like(b.BarcodeValue, like)).Select(b => b.ProductId));
            var products = await _context.Products.AsNoTracking()
                .Where(p => matching.Contains(p.Id))
                .Select(p => new { p.Id, p.Name, p.SuggestedRetailPrice, Key = p.Name.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي") })
                .OrderByDescending(x => EF.Functions.Like(x.Key, starts)).ThenBy(x => x.Name).Take(PerSection)
                .ToListAsync(cancellationToken);
            hits.AddRange(products.Select(p => new SearchHitDto(
                "product", "صنف", p.Id, p.Name, "دليل الأصناف", Link("/catalog", "search", p.Name), p.SuggestedRetailPrice)));

            var categories = await _context.ProductCategories.AsNoTracking()
                .Select(c => new { c.Id, c.Name, Key = c.Name.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي") }).Where(x => EF.Functions.Like(x.Key, like))
                .OrderByDescending(x => EF.Functions.Like(x.Key, starts)).ThenBy(x => x.Name).Take(PerSection).ToListAsync(cancellationToken);
            hits.AddRange(categories.Select(c => new SearchHitDto(
                "category", "قسم أصناف", c.Id, c.Name, "دليل الأصناف", Link("/catalog?tab=categories", "focus", c.Name))));
        }

        if (await can(PermissionCodes.CustomersManage))
        {
            var customers = await _context.Customers.AsNoTracking()
                .Select(c => new { c.Id, c.FullName, c.Phone, Key = c.FullName.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي") })
                .Where(x => EF.Functions.Like(x.Key, like) || (x.Phone != null && EF.Functions.Like(x.Phone, like)))
                .OrderByDescending(x => EF.Functions.Like(x.Key, starts)).ThenBy(x => x.FullName).Take(PerSection).ToListAsync(cancellationToken);
            hits.AddRange(customers.Select(c => new SearchHitDto(
                "customer", "زبون", c.Id, c.FullName, c.Phone, Link("/customers", "search", c.Phone ?? c.FullName))));

            var coupons = await _context.Coupons.AsNoTracking().Where(c => EF.Functions.Like(c.Code, like))
                .OrderBy(c => c.Code).Take(PerSection).Select(c => new { c.Id, c.Code }).ToListAsync(cancellationToken);
            hits.AddRange(coupons.Select(c => new SearchHitDto(
                "coupon", "كوبون", c.Id, c.Code, "كوبونات الخصم", Link("/coupons", "focus", c.Code))));
        }

        if (await can(PermissionCodes.SuppliersManage))
        {
            var suppliers = await _context.Suppliers.AsNoTracking()
                .Select(s => new { s.Id, s.Name, s.Phone, s.ContactName, Key = s.Name.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي") })
                .Where(x => EF.Functions.Like(x.Key, like) || (x.Phone != null && EF.Functions.Like(x.Phone, like))
                    || (x.ContactName != null && EF.Functions.Like(x.ContactName, like)))
                .OrderByDescending(x => EF.Functions.Like(x.Key, starts)).ThenBy(x => x.Name).Take(PerSection).ToListAsync(cancellationToken);
            hits.AddRange(suppliers.Select(s => new SearchHitDto(
                "supplier", "مورد", s.Id, s.Name, s.Phone ?? s.ContactName, Link("/suppliers", "search", s.Name))));
        }

        if (await can(PermissionCodes.FinanceManage))
        {
            var employees = await _context.Employees.AsNoTracking()
                .Select(e => new { e.Id, e.BranchId, e.FullName, e.Phone, Key = e.FullName.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي") })
                .Where(x => EF.Functions.Like(x.Key, like) || (x.Phone != null && EF.Functions.Like(x.Phone, like)))
                .OrderByDescending(x => EF.Functions.Like(x.Key, starts)).ThenBy(x => x.FullName).Take(PerSection).ToListAsync(cancellationToken);
            hits.AddRange(employees.Select(e => new SearchHitDto(
                "employee", "موظف", e.Id, e.FullName, e.Phone, Link($"/employees?branch={e.BranchId}", "focus", e.FullName))));
        }

        if (await can(PermissionCodes.PartnersManage))
        {
            var partners = await _context.Partners.AsNoTracking()
                .Select(p => new { p.Id, p.BranchId, p.FullName, Key = p.FullName.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي") }).Where(x => EF.Functions.Like(x.Key, like))
                .OrderByDescending(x => EF.Functions.Like(x.Key, starts)).ThenBy(x => x.FullName).Take(PerSection).ToListAsync(cancellationToken);
            hits.AddRange(partners.Select(p => new SearchHitDto(
                "partner", "شريك", p.Id, p.FullName, "الشركاء", Link($"/partners?branch={p.BranchId}", "focus", p.FullName))));
        }

        if (await can(PermissionCodes.UsersManage))
        {
            var users = await _context.Users.AsNoTracking().Where(u => u.Id != User.SystemUserId)
                .Select(u => new { u.Id, u.FullName, u.Username, Key = u.FullName.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي") })
                .Where(x => EF.Functions.Like(x.Key, like) || EF.Functions.Like(x.Username, like))
                .OrderByDescending(x => EF.Functions.Like(x.Key, starts)).ThenBy(x => x.FullName).Take(PerSection).ToListAsync(cancellationToken);
            hits.AddRange(users.Select(u => new SearchHitDto(
                "user", "مستخدم", u.Id, u.FullName, u.Username, Link("/users", "search", u.Username))));
        }

        if (await can(PermissionCodes.BranchesManage))
        {
            var branches = await _context.Branches.AsNoTracking()
                .Select(b => new { b.Id, b.Name, b.Code, Key = b.Name.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي") })
                .Where(x => EF.Functions.Like(x.Key, like) || EF.Functions.Like(x.Code, like))
                .OrderBy(x => x.Name).Take(PerSection).ToListAsync(cancellationToken);
            hits.AddRange(branches.Select(b => new SearchHitDto(
                "branch", "فرع", b.Id, b.Name, b.Code, Link("/branches", "focus", b.Name))));
        }

        if (await can(PermissionCodes.SystemSettingsManage))
        {
            hits.AddRange(GetAdminSettingsHandler.ManagedSettings
                .Where(s => Normalize(s.Label).Contains(text, StringComparison.OrdinalIgnoreCase)).Take(PerSection)
                .Select(s => new SearchHitDto("setting", "إعداد", null, s.Label, "إعدادات حسّاسة", Link("/admin-settings", "focus", s.Label))));
        }
    }

    private async Task SearchDocumentsAsync(
        List<SearchHitDto> hits, string like, Func<string, Task<bool>> can, CancellationToken cancellationToken)
    {
        if (await can(PermissionCodes.SalesCreate))
        {
            var sales = await (
                from s in _context.SaleInvoices.AsNoTracking()
                join c in _context.Customers.IgnoreQueryFilters().AsNoTracking() on s.CustomerId equals (Guid?)c.Id into cs
                from c in cs.DefaultIfEmpty()
                select new
                {
                    s.Id, s.InvoiceNumber, s.TotalAmount, s.CreatedAtUtc, Phone = c.Phone ?? s.CustomerPhoneSnapshot,
                    Name = (string?)c.FullName ?? s.CustomerNameSnapshot
                })
                .Where(x => EF.Functions.Like(x.InvoiceNumber, like) || (x.Phone != null && EF.Functions.Like(x.Phone, like))
                    || (x.Name != null && EF.Functions.Like(x.Name.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي"), like)))
                .OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id).Take(PerSection).ToListAsync(cancellationToken);
            hits.AddRange(sales.Select(s => new SearchHitDto(
                "sale", "فاتورة بيع", s.Id, s.InvoiceNumber, s.Name ?? s.Phone, Link("/sales", "search", s.InvoiceNumber), s.TotalAmount, s.CreatedAtUtc)));

            var orders = await (
                from o in _context.Orders.AsNoTracking()
                join c in _context.Customers.IgnoreQueryFilters().AsNoTracking() on o.CustomerId equals c.Id
                where o.Status == OrderStatus.Pending || o.Status == OrderStatus.Accepted
                select new { o.Id, o.CreatedAtUtc, c.FullName, c.Phone, Key = c.FullName.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي") })
                .Where(x => EF.Functions.Like(x.Key, like) || (x.Phone != null && EF.Functions.Like(x.Phone, like)))
                .OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id).Take(PerSection).ToListAsync(cancellationToken);
            hits.AddRange(orders.Select(o => new SearchHitDto(
                "order", "طلب توصيل", o.Id, o.FullName, o.Phone, Link("/orders", "focus", o.FullName), null, o.CreatedAtUtc)));
        }

        if (await can(PermissionCodes.ReturnsProcess))
        {
            var returns = await (
                from r in _context.ReturnInvoices.AsNoTracking()
                join s in _context.SaleInvoices.AsNoTracking() on r.OriginalSaleInvoiceId equals s.Id
                where EF.Functions.Like(r.InvoiceNumber, like) || EF.Functions.Like(s.InvoiceNumber, like)
                orderby r.CreatedAtUtc descending, r.Id
                select new { r.Id, r.InvoiceNumber, r.TotalAmount, r.CreatedAtUtc, Original = s.InvoiceNumber })
                .Take(PerSection).ToListAsync(cancellationToken);
            hits.AddRange(returns.Select(r => new SearchHitDto(
                "return", "فاتورة إرجاع", r.Id, r.InvoiceNumber, $"من {r.Original}", Link("/returns", "search", r.Original), r.TotalAmount, r.CreatedAtUtc)));
        }

        if (await can(PermissionCodes.PurchasingCreate))
        {
            var purchases = await (
                from p in _context.PurchaseInvoices.AsNoTracking()
                join s in _context.Suppliers.IgnoreQueryFilters().AsNoTracking() on p.SupplierId equals (Guid?)s.Id into ss
                from s in ss.DefaultIfEmpty()
                select new { p.Id, p.InvoiceNumber, p.SupplierInvoiceReference, p.TotalAmount, p.CreatedAtUtc, Supplier = (string?)s.Name })
                .Where(x => EF.Functions.Like(x.InvoiceNumber, like)
                    || (x.SupplierInvoiceReference != null && EF.Functions.Like(x.SupplierInvoiceReference, like))
                    || (x.Supplier != null && EF.Functions.Like(x.Supplier.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي"), like)))
                .OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id).Take(PerSection).ToListAsync(cancellationToken);
            hits.AddRange(purchases.Select(p => new SearchHitDto(
                "purchase", "فاتورة شراء", p.Id, p.InvoiceNumber, p.Supplier ?? "رصيد افتتاحي", Link("/purchases", "search", p.InvoiceNumber),
                p.TotalAmount, p.CreatedAtUtc)));
        }

        if (await can(PermissionCodes.StockTransferManage))
        {
            var transfers = await _context.StockTransfers.AsNoTracking().Where(t => EF.Functions.Like(t.TransferNumber, like))
                .OrderByDescending(t => t.DispatchedAtUtc).ThenBy(t => t.Id).Take(PerSection)
                .Select(t => new { t.Id, t.TransferNumber, t.DispatchedAtUtc }).ToListAsync(cancellationToken);
            hits.AddRange(transfers.Select(t => new SearchHitDto(
                "transfer", "نقل مخزون", t.Id, t.TransferNumber, null, Link("/stock-transfers", "search", t.TransferNumber), null, t.DispatchedAtUtc)));
        }

        if (await can(PermissionCodes.StocktakeManage))
        {
            var stocktakes = await (
                from s in _context.Stocktakes.AsNoTracking()
                join b in _context.Branches.IgnoreQueryFilters().AsNoTracking() on s.BranchId equals b.Id
                where EF.Functions.Like(s.StocktakeNumber, like) || EF.Functions.Like(b.Name.Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي"), like)
                orderby s.CreatedAtUtc descending, s.Id
                select new { s.Id, s.StocktakeNumber, s.CreatedAtUtc, Branch = b.Name })
                .Take(PerSection).ToListAsync(cancellationToken);
            hits.AddRange(stocktakes.Select(s => new SearchHitDto(
                "stocktake", "جرد", s.Id, s.StocktakeNumber, s.Branch, $"/stocktakes/{s.Id}", null, s.CreatedAtUtc)));
        }
    }

    private static string Link(string path, string parameter, string value) =>
        $"{path}{(path.Contains('?') ? '&' : '?')}{parameter}={Uri.EscapeDataString(value)}";

    // % و_ و[ بيصيروا "أي حرف" بـLIKE - بنشيلهم.
    private static string Normalize(string? value)
    {
        var text = new string((value ?? "").Where(c => c is not ('%' or '_' or '[' or ']') && !char.IsControl(c)).ToArray()).Trim();
        return (text.Length > 100 ? text[..100] : text).Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا").Replace("ة", "ه").Replace("ى", "ي");
    }
}
