using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Costing;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.Identity;
using SupermarketSystem.Domain.Inventory;

namespace SupermarketSystem.Application.Inventory.ReceiveStockTransfer;

public sealed record ReceiveStockTransferCommand(Guid StockTransferId);

public sealed record ReceiveStockTransferResponse(Guid StockTransferId, string TransferNumber);

/// <summary>
/// خطوة الاستلام - البضاعة وصلت فعليًا للفرع الوجهة، تُضاف لمخزونه الآن
/// فقط (لا وقت الإرسال). لمنتج متتبَّع دفعات: نلاقي دفعة موجودة أصلًا
/// بالفرع الوجهة بنفس رقم الدفعة (BatchNumber)، أو ننشئ وحدة جديدة لو
/// أول مرة توصل هذا الرقم لهالفرع - نفس نمط CompletePurchaseInvoiceHandler
/// بالضبط لإنشاء الدفعات.
/// </summary>
public sealed class ReceiveStockTransferHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ICatalogVersionService _catalogVersionService;
    private readonly IStockOperations _stockOperations;
    private readonly ITransactionalExecutor _transactionalExecutor;

    public ReceiveStockTransferHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        IDateTimeProvider dateTimeProvider,
        ICatalogVersionService catalogVersionService,
        IStockOperations stockOperations,
        ITransactionalExecutor transactionalExecutor)
    {
        _stockOperations = stockOperations;
        _transactionalExecutor = transactionalExecutor;
        _context = context;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
        _catalogVersionService = catalogVersionService;
    }

    public async Task<Result<ReceiveStockTransferResponse>> HandleAsync(
        ReceiveStockTransferCommand command, CancellationToken cancellationToken)
    {
        var transfer = await _context.StockTransfers
            .Include(t => t.Items)
            .FirstOrDefaultAsync(t => t.Id == command.StockTransferId, cancellationToken);

        if (transfer is null)
        {
            return Result.Failure<ReceiveStockTransferResponse>(
                Error.NotFound("StockTransfer.NotFound", $"عملية النقل '{command.StockTransferId}' غير موجودة."));
        }

        if (!_currentUser.IsCrossBranchAccessAllowed && _currentUser.BranchId != transfer.DestinationBranchId)
        {
            return Result.Failure<ReceiveStockTransferResponse>(
                Error.Forbidden("StockTransfer.BranchNotAllowed", "الاستلام من الفرع اللي وصلته البضاعة بس."));
        }

        if (transfer.Status != StockTransferStatus.Dispatched)
        {
            return Result.Failure<ReceiveStockTransferResponse>(
                Error.Conflict("StockTransfer.NotDispatched", "عملية النقل هذه مُستلَمة أصلًا."));
        }

        var actorUserId = _currentUser.UserId ?? User.SystemUserId;
        var occurredAtUtc = _dateTimeProvider.UtcNow;
        var newStockMovements = new List<StockMovement>();
        var batchReceipts = new List<(Guid BatchId, decimal Quantity, decimal UnitCost)>();
        var newBatchStocks = new Dictionary<Guid, Domain.Inventory.Stock>();
        var newBatches = new Dictionary<(Guid ProductId, string BatchNumber), ProductBatch>();
        var stockIncreases = new Dictionary<(Guid ProductId, Guid? ProductBatchId), decimal>();

        foreach (var item in transfer.Items)
        {
            Guid? destinationBatchId = null;

            if (item.BatchNumber is not null)
            {
                // التكلفة تترحّل من دفعة المصدر - نقل بين فروع مش شراء
                // جديد، فلا تكلفة جديدة فعليًا تُدفَع. صفر هون كان
                // بيخلي CompleteSaleCommand يسجّل UnitCostSnapshot=0
                // لأي بيع من هالدفعة لاحقًا (ربح مُضخَّم وهميًا) - راجع
                // تعليق PROFIT ASSUMPTION بـCompleteSaleCommand.
                // تكلفة لحظة الإرسال (BaseUnitCost): الدفعة المصدر ممكن ينشرى عليها بسعر تاني قبل ما توصل البضاعة. نقل قديم = تكلفتها الحالية.
                var sourceUnitCost = item.BaseUnitCost is { } sentCost ? sentCost : item.SourceProductBatchId is { } sourceBatchId
                    ? await _context.ProductBatches.IgnoreQueryFilters().AsNoTracking()
                        .Where(b => b.Id == sourceBatchId)
                        .Select(b => (decimal?)b.UnitCost)
                        .FirstOrDefaultAsync(cancellationToken)
                    : null;

                var existingBatch = newBatches.GetValueOrDefault((item.ProductId, item.BatchNumber)) ?? await _context.ProductBatches.AsNoTracking().FirstOrDefaultAsync(
                    b => b.ProductId == item.ProductId && b.BranchId == transfer.DestinationBranchId && b.BatchNumber == item.BatchNumber,
                    cancellationToken);

                if (existingBatch is null)
                {
                    var newBatch = new ProductBatch(item.ProductId, transfer.DestinationBranchId, item.BatchNumber, item.BatchExpiryDate, unitCost: sourceUnitCost ?? 0m);
                    _context.ProductBatches.Add(newBatch);
                    destinationBatchId = newBatch.Id;
                    newBatches[(item.ProductId, item.BatchNumber)] = newBatch;
                    var newStock = new Domain.Inventory.Stock(item.ProductId, transfer.DestinationBranchId, newBatch.Id);
                    _context.Stocks.Add(newStock);
                    newBatchStocks[newBatch.Id] = newStock;
                }
                else
                {
                    destinationBatchId = existingBatch.Id;
                    if (sourceUnitCost is { } receivedCost)
                    {
                        if (newBatchStocks.TryGetValue(existingBatch.Id, out var createdStock))
                        {
                            existingBatch.BlendCost(createdStock.QuantityOnHand, item.QuantityBase, receivedCost);
                        }
                        else
                        {
                            batchReceipts.Add((existingBatch.Id, item.QuantityBase, receivedCost));
                        }
                    }
                }

                item.SetDestinationBatch(destinationBatchId.Value);
            }

            if (destinationBatchId is { } batchId && newBatchStocks.TryGetValue(batchId, out var batchStock))
            {
                batchStock.Increase(item.QuantityBase);
            }
            else
            {
                var key = (item.ProductId, destinationBatchId);
                stockIncreases[key] = stockIncreases.GetValueOrDefault(key) + item.QuantityBase;
            }

            newStockMovements.Add(new StockMovement(
                item.ProductId, transfer.DestinationBranchId, item.ProductUnitId, destinationBatchId,
                item.QuantityBase, MovementType.TransferIn, reason: null, occurredAtUtc, actorUserId,
                StockMovementReferenceType.StockTransferItem, item.Id));
        }

        var shelfReceipts = transfer.Items
            .Where(i => i.DestinationProductBatchId is null && i.BaseUnitCost is not null)
            .Select(i => (i.ProductId, i.QuantityBase, i.BaseUnitCost!.Value))
            .ToList();

        transfer.MarkReceived(actorUserId, occurredAtUtc);
        _context.StockMovements.AddRange(newStockMovements);

        // ترتيب قفل البيع (صنف ← دفعة)، والمخزون قبل الحفظ - نفس CompletePurchaseInvoiceHandler. استلامين متزامنين لنفس النقل:
        // RowVersion على StockTransfer بيرجّع التاني كله.
        var saved = await _transactionalExecutor.ExecuteAsync<bool>(async ct =>
        {
            foreach (var ((productId, stockBatchId), quantity) in stockIncreases.OrderBy(s => s.Key.ProductId).ThenBy(s => s.Key.ProductBatchId))
            {
                await _stockOperations.IncreaseAsync(productId, transfer.DestinationBranchId, stockBatchId, quantity, ct);
            }

            await BatchCostBlender.ApplyAsync(_context, batchReceipts, occurredAtUtc, ct);
            await ShelfCostRecorder.ApplyAsync(_context, transfer.DestinationBranchId, shelfReceipts, occurredAtUtc, ct);
            await _context.SaveChangesAsync(ct);
            await _catalogVersionService.IncrementVersionAsync(ct);
            return Result.Success(true);
        }, cancellationToken);
        if (saved.IsFailure)
        {
            return Result.Failure<ReceiveStockTransferResponse>(saved.Error!);
        }

        return Result.Success(new ReceiveStockTransferResponse(transfer.Id, transfer.TransferNumber));
    }
}
