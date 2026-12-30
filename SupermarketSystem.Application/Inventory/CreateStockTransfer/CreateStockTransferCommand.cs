using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Sales.Common;
using SupermarketSystem.Domain.Common;
using SupermarketSystem.Domain.Identity;
using SupermarketSystem.Domain.Inventory;

namespace SupermarketSystem.Application.Inventory.CreateStockTransfer;

public sealed record CreateStockTransferItemDto(
    Guid ProductId,
    Guid ProductUnitId,
    decimal Quantity,
    // مطلوب لمنتج متتبَّع دفعات فقط - الدفعة بالفرع المصدر اللي رح تُخصَم منها.
    Guid? SourceProductBatchId);

public sealed record CreateStockTransferCommand(
    Guid SourceBranchId,
    Guid DestinationBranchId,
    IReadOnlyList<CreateStockTransferItemDto> Items,
    // مفتاح عدم التكرار = رقم النقل نفسه: إعادة إرسال بعد انقطاع النت بترجّع نفس النقل بدل ما تخصم البضاعة مرتين.
    Guid? ClientRequestId = null);

public sealed record CreateStockTransferResponse(Guid StockTransferId, string TransferNumber);

public static class CreateStockTransferValidator
{
    public static Error? Validate(CreateStockTransferCommand command)
    {
        if (command.SourceBranchId == Guid.Empty)
        {
            return Error.Validation("StockTransfer.SourceBranchRequired", "الفرع المصدر مطلوب.");
        }

        if (command.DestinationBranchId == Guid.Empty)
        {
            return Error.Validation("StockTransfer.DestinationBranchRequired", "الفرع الوجهة مطلوب.");
        }

        if (command.SourceBranchId == command.DestinationBranchId)
        {
            return Error.Validation("StockTransfer.SameBranch", "الفرع المصدر والوجهة لازم يكونوا مختلفين.");
        }

        if (command.Items.Count == 0)
        {
            return Error.Validation("StockTransfer.ItemsRequired", "صنف واحد على الأقل مطلوب.");
        }

        foreach (var item in command.Items)
        {
            if (item.ProductId == Guid.Empty || item.ProductUnitId == Guid.Empty)
            {
                return Error.Validation("StockTransfer.ItemProductRequired", "كل سطر يحتاج منتج ووحدة.");
            }

            if (!MoneyInputPolicy.IsStorableQuantity(item.Quantity))
            {
                return Error.Validation("StockTransfer.ItemQuantityInvalid", "كل سطر يحتاج كمية موجبة.");
            }
        }

        return null;
    }
}

/// <summary>
/// خطوة الإرسال - البضاعة تخرج فعليًا من الفرع المصدر فورًا (خصم ذري
/// IStockOperations بترتيب قفل البيع: صنف ← دفعة). الفرع الوجهة ما بيتأثر إطلاقًا لحد خطوة الاستلام المنفصلة
/// (ReceiveStockTransferCommand) - البضاعة "بالطريق" فترة انتقالية مقصودة.
/// </summary>
public sealed class CreateStockTransferHandler
{
    private readonly IApplicationDbContext _context;
    private readonly IDocumentNumberGenerator _documentNumberGenerator;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ICatalogVersionService _catalogVersionService;
    private readonly IStockOperations _stockOperations;
    private readonly ITransactionalExecutor _transactionalExecutor;

    public CreateStockTransferHandler(
        IApplicationDbContext context,
        IDocumentNumberGenerator documentNumberGenerator,
        ICurrentUserContext currentUser,
        IDateTimeProvider dateTimeProvider,
        ICatalogVersionService catalogVersionService,
        IStockOperations stockOperations,
        ITransactionalExecutor transactionalExecutor)
    {
        _stockOperations = stockOperations;
        _transactionalExecutor = transactionalExecutor;
        _context = context;
        _documentNumberGenerator = documentNumberGenerator;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
        _catalogVersionService = catalogVersionService;
    }

    public async Task<Result<CreateStockTransferResponse>> HandleAsync(
        CreateStockTransferCommand command, CancellationToken cancellationToken)
    {
        var validationError = CreateStockTransferValidator.Validate(command);
        if (validationError is not null)
        {
            return Result.Failure<CreateStockTransferResponse>(validationError);
        }

        if (!_currentUser.IsCrossBranchAccessAllowed && _currentUser.BranchId != command.SourceBranchId)
        {
            return Result.Failure<CreateStockTransferResponse>(
                Error.Forbidden("StockTransfer.BranchNotAllowed", "ما بتقدر تنقل بضاعة من فرع غير فرعك."));
        }

        if (command.ClientRequestId is { } requestId
            && await _context.StockTransfers.IgnoreQueryFilters().AsNoTracking()
                .Where(t => t.Id == requestId && t.SourceBranchId == command.SourceBranchId).Select(t => t.TransferNumber)
                .FirstOrDefaultAsync(cancellationToken) is { } savedNumber)
        {
            return Result.Success(new CreateStockTransferResponse(requestId, savedNumber));
        }

        var sourceExists = await _context.Branches.AsNoTracking().AnyAsync(b => b.Id == command.SourceBranchId, cancellationToken);
        if (!sourceExists)
        {
            return Result.Failure<CreateStockTransferResponse>(
                Error.NotFound("StockTransfer.SourceBranchNotFound", $"الفرع '{command.SourceBranchId}' غير موجود."));
        }

        var destinationExists = await _context.Branches.AsNoTracking().AnyAsync(b => b.Id == command.DestinationBranchId, cancellationToken);
        if (!destinationExists)
        {
            return Result.Failure<CreateStockTransferResponse>(
                Error.NotFound("StockTransfer.DestinationBranchNotFound", $"الفرع '{command.DestinationBranchId}' غير موجود."));
        }

        var productIds = command.Items.Select(i => i.ProductId).Distinct().ToList();
        var products = await _context.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Name, p.IsBatchTracked })
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        var missingProduct = productIds.FirstOrDefault(id => !products.ContainsKey(id));
        if (missingProduct != default)
        {
            return Result.Failure<CreateStockTransferResponse>(
                Error.NotFound("StockTransfer.ProductNotFound", $"المنتج '{missingProduct}' غير موجود."));
        }

        var unitIds = command.Items.Select(i => i.ProductUnitId).Distinct().ToList();
        var units = await _context.ProductUnits.AsNoTracking()
            .Where(u => unitIds.Contains(u.Id))
            .Select(u => new { u.Id, u.ProductId, u.ConversionFactorToBase })
            .ToDictionaryAsync(u => u.Id, cancellationToken);

        foreach (var item in command.Items)
        {
            if (!units.TryGetValue(item.ProductUnitId, out var unit) || unit.ProductId != item.ProductId)
            {
                return Result.Failure<CreateStockTransferResponse>(
                    Error.Validation("StockTransfer.UnitProductMismatch", $"الوحدة '{item.ProductUnitId}' لا تطابق منتجها."));
            }
        }

        var batchIds = command.Items.Where(i => i.SourceProductBatchId is not null)
            .Select(i => i.SourceProductBatchId!.Value).Distinct().ToList();
        var batches = batchIds.Count == 0
            ? new Dictionary<Guid, (Guid ProductId, Guid BranchId, string BatchNumber, DateOnly? ExpiryDate)>()
            : await _context.ProductBatches.AsNoTracking()
                .Where(b => batchIds.Contains(b.Id))
                .Select(b => new { b.Id, b.ProductId, b.BranchId, b.BatchNumber, b.ExpiryDate })
                .ToDictionaryAsync(b => b.Id, b => (b.ProductId, b.BranchId, b.BatchNumber, b.ExpiryDate), cancellationToken);

        foreach (var item in command.Items)
        {
            var product = products[item.ProductId];

            if (product.IsBatchTracked && item.SourceProductBatchId is null)
            {
                return Result.Failure<CreateStockTransferResponse>(
                    Error.Validation("StockTransfer.BatchRequired", $"المنتج '{item.ProductId}' يتتبّع دفعات - حدّد الدفعة المصدر."));
            }

            if (item.SourceProductBatchId is { } batchId)
            {
                if (!batches.TryGetValue(batchId, out var batch) || batch.ProductId != item.ProductId || batch.BranchId != command.SourceBranchId)
                {
                    return Result.Failure<CreateStockTransferResponse>(
                        Error.Validation("StockTransfer.BatchMismatch", $"الدفعة '{batchId}' لا تخص هذا المنتج بالفرع المصدر."));
                }
            }
        }

        var invoiceNumber = await _documentNumberGenerator.GetNextNumberAsync(
            command.SourceBranchId, DocumentType.StockTransfer, cancellationToken);

        var actorUserId = _currentUser.UserId ?? User.SystemUserId;
        var occurredAtUtc = _dateTimeProvider.UtcNow;

        var transfer = new StockTransfer(command.SourceBranchId, command.DestinationBranchId, invoiceNumber, actorUserId, occurredAtUtc, command.ClientRequestId);
        var newStockMovements = new List<StockMovement>();

        // تكلفة البضاعة لحظة خروجها: بتروح معها للفرع الوجهة (دفعة = تكلفة دفعتها، غيرها = متوسط الفرع المصدر).
        var (batchCosts, averageCosts) = await SaleUnitCosts.LoadAsync(
            _context, command.SourceBranchId, command.Items.Select(i => (i.ProductId, i.SourceProductBatchId)).ToList(), occurredAtUtc, cancellationToken);

        foreach (var itemDto in command.Items)
        {
            var unit = units[itemDto.ProductUnitId];
            var quantityBase = itemDto.Quantity * unit.ConversionFactorToBase;

            string? batchNumber = null;
            DateOnly? batchExpiryDate = null;
            if (itemDto.SourceProductBatchId is { } sourceBatchId)
            {
                var batch = batches[sourceBatchId];
                batchNumber = batch.BatchNumber;
                batchExpiryDate = batch.ExpiryDate;
            }

            var item = transfer.AddItem(itemDto.ProductId, itemDto.ProductUnitId, quantityBase, itemDto.SourceProductBatchId, batchNumber, batchExpiryDate,
                itemDto.SourceProductBatchId is { } costBatchId
                    ? batchCosts.TryGetValue(costBatchId, out var batchCost) ? batchCost : null
                    : averageCosts.TryGetValue(itemDto.ProductId, out var averageCost) ? Math.Round(averageCost, 6) : null);

            newStockMovements.Add(new StockMovement(
                itemDto.ProductId, command.SourceBranchId, itemDto.ProductUnitId, itemDto.SourceProductBatchId,
                quantityBase, MovementType.TransferOut, reason: null, occurredAtUtc, actorUserId,
                StockMovementReferenceType.StockTransferItem, item.Id));
        }

        _context.StockTransfers.Add(transfer);
        _context.StockMovements.AddRange(newStockMovements);

        var saved = await _transactionalExecutor.ExecuteAsync<bool>(async ct =>
        {
            foreach (var movement in newStockMovements.OrderBy(m => m.ProductId).ThenBy(m => m.ProductBatchId))
            {
                var outcome = await _stockOperations.TryDecreaseAsync(
                    movement.ProductId, movement.BranchId, movement.ProductBatchId, movement.QuantityBase, allowNegative: false, ct);
                if (outcome == StockDecrementOutcome.Failed)
                {
                    return Result.Failure<bool>(Error.BusinessRule(
                        "StockTransfer.InsufficientStock", $"المخزون غير كافٍ للصنف '{products[movement.ProductId].Name}' بالفرع المصدر."));
                }
            }

            await _context.SaveChangesAsync(ct);
            await _catalogVersionService.IncrementVersionAsync(ct);
            return Result.Success(true);
        }, cancellationToken);
        if (saved.IsFailure)
        {
            return Result.Failure<CreateStockTransferResponse>(saved.Error!);
        }

        return Result.Success(new CreateStockTransferResponse(transfer.Id, transfer.TransferNumber));
    }
}
