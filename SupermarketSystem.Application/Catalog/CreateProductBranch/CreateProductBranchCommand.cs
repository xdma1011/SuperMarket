using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.Catalog;

namespace SupermarketSystem.Application.Catalog.CreateProductBranch;

public sealed record CreateProductBranchCommand(
    Guid ProductId,
    Guid BranchId,
    decimal SellingPrice,
    decimal? MinimumStock,
    decimal? MaximumStock);

public sealed record CreateProductBranchResponse(Guid ProductBranchId, decimal SellingPrice);

public static class CreateProductBranchValidator
{
    public static Error? Validate(CreateProductBranchCommand command)
    {
        if (command.ProductId == Guid.Empty)
        {
            return Error.Validation("ProductBranch.ProductRequired", "اختار الصنف.");
        }

        if (command.BranchId == Guid.Empty)
        {
            return Error.Validation("ProductBranch.BranchRequired", "اختار الفرع.");
        }

        if (command.SellingPrice < 0)
        {
            return Error.Validation("ProductBranch.SellingPriceNegative", "سعر البيع ما بيصير يكون بالسالب.");
        }

        if (command.MinimumStock is < 0 || command.MaximumStock is < 0)
        {
            return Error.Validation("ProductBranch.StockThresholdNegative", "حدود المخزون ما بيصير تكون بالسالب.");
        }

        if (command.MinimumStock is not null && command.MaximumStock is not null
            && command.MinimumStock > command.MaximumStock)
        {
            return Error.Validation("ProductBranch.MinExceedsMax", "الحد الأدنى للمخزون أكبر من الحد الأعلى.");
        }

        return null;
    }
}

/// <summary>
/// A product is not sellable at a branch until this row exists — there is no
/// implicit fallback price (Architecture Review §1/§2 v2). This is the
/// explicit "onboard this product to this branch" action.
/// </summary>
public sealed class CreateProductBranchHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICatalogVersionService _catalogVersionService;

    public CreateProductBranchHandler(IApplicationDbContext context, ICatalogVersionService catalogVersionService)
    {
        _context = context;
        _catalogVersionService = catalogVersionService;
    }

    public async Task<Result<CreateProductBranchResponse>> HandleAsync(
        CreateProductBranchCommand command,
        CancellationToken cancellationToken)
    {
        var validationError = CreateProductBranchValidator.Validate(command);
        if (validationError is not null)
        {
            return Result.Failure<CreateProductBranchResponse>(validationError);
        }

        var productExists = await _context.Products.AsNoTracking().AnyAsync(p => p.Id == command.ProductId, cancellationToken);
        if (!productExists)
        {
            return Result.Failure<CreateProductBranchResponse>(
                Error.NotFound("ProductBranch.ProductNotFound", "الصنف مش موجود."));
        }

        var branchExists = await _context.Branches.AsNoTracking().AnyAsync(b => b.Id == command.BranchId, cancellationToken);
        if (!branchExists)
        {
            return Result.Failure<CreateProductBranchResponse>(
                Error.NotFound("ProductBranch.BranchNotFound", "الفرع مش موجود."));
        }

        // Pre-check for a friendly 409; the unique index on
        // (ProductId, BranchId) is the real guarantee under concurrency.
        var alreadyExists = await _context.ProductBranches
            .AsNoTracking()
            .AnyAsync(pb => pb.ProductId == command.ProductId && pb.BranchId == command.BranchId, cancellationToken);

        if (alreadyExists)
        {
            return Result.Failure<CreateProductBranchResponse>(
                Error.Conflict("ProductBranch.AlreadyExists", "الصنف مربوط بهالفرع من قبل."));
        }

        var productBranch = new ProductBranch(command.ProductId, command.BranchId, command.SellingPrice);
        productBranch.SetStockThresholds(command.MinimumStock, command.MaximumStock);

        _context.ProductBranches.Add(productBranch);

        await _context.SaveChangesAsync(cancellationToken);
        await _catalogVersionService.IncrementVersionAsync(cancellationToken);

        return Result.Success(new CreateProductBranchResponse(productBranch.Id, productBranch.SellingPrice));
    }
}
