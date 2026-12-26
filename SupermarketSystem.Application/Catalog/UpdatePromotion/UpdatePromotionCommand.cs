using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;

namespace SupermarketSystem.Application.Catalog.UpdatePromotion;

public sealed record UpdatePromotionCommand(
    Guid PromotionId,
    string Title,
    int BundleQuantity,
    decimal BundlePrice,
    decimal? MaxQuantityPerInvoice,
    DateTime StartAtUtc,
    DateTime EndAtUtc);

/// <summary>
/// تعديل تفاصيل عرض قائم - لا يأثر على الفواتير القديمة إطلاقًا
/// (Snapshot ثابت بـSaleInvoiceItem، راجع تعليق Promotion.cs) ولا على
/// ربط الفروع (فيه commands منفصلة لهذا - SetPromotionBranchActive).
/// تغيير شروط الحساب (الكمية/السعر/السقف) لعرض بلّش = عرض جديد بدل القديم (Promotion.ReplaceFromNow).
/// </summary>
public sealed class UpdatePromotionHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICatalogVersionService _catalogVersionService;
    private readonly IDateTimeProvider _dateTimeProvider;

    public UpdatePromotionHandler(
        IApplicationDbContext context, ICatalogVersionService catalogVersionService, IDateTimeProvider dateTimeProvider)
    {
        _dateTimeProvider = dateTimeProvider;
        _context = context;
        _catalogVersionService = catalogVersionService;
    }

    public async Task<Result> HandleAsync(UpdatePromotionCommand command, CancellationToken cancellationToken)
    {
        var promotion = await _context.Promotions.Include(p => p.Branches).FirstOrDefaultAsync(p => p.Id == command.PromotionId, cancellationToken);
        if (promotion is null)
        {
            return Result.Failure(Error.NotFound("Promotion.NotFound", "العرض مش موجود."));
        }

        try
        {
            var now = _dateTimeProvider.UtcNow;
            var termsChanged = promotion.BundleQuantity != command.BundleQuantity
                || promotion.BundlePrice != command.BundlePrice
                || promotion.MaxQuantityPerInvoice != command.MaxQuantityPerInvoice;

            if (termsChanged && promotion.StartAtUtc < now && command.EndAtUtc > now)
            {
                _context.Promotions.Add(promotion.ReplaceFromNow(
                    command.Title, command.BundleQuantity, command.BundlePrice,
                    command.MaxQuantityPerInvoice, command.StartAtUtc, command.EndAtUtc, now));
            }
            else
            {
                promotion.UpdateDetails(
                    command.Title, command.BundleQuantity, command.BundlePrice,
                    command.MaxQuantityPerInvoice, command.StartAtUtc, command.EndAtUtc);
            }
        }
        catch (Domain.Common.DomainException ex)
        {
            return Result.Failure(Error.Validation("Promotion.InvalidDetails", ex.Message));
        }

        await _context.SaveChangesAsync(cancellationToken);
        await _catalogVersionService.IncrementVersionAsync(cancellationToken);
        return Result.Success();
    }
}
