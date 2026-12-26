using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.Inventory;

namespace SupermarketSystem.Application.Inventory.RecordComplimentaryIssue;

public static class ComplimentarySettingsKeys
{
    /// <summary>
    /// حد الكمية اليومي (لكل منتج، مجموع كل الفروع) قبل ما تُعلَّم عملية
    /// ضيافة تلقائيًا للمراجعة الإدارية. "سماح مع مراجعة" — نفس فلسفة
    /// AllowWithReview بكل النظام: العملية بتنجح دائمًا، بس تجاوز الحد
    /// بيعلّمها كـNeedsReview بدل ما يوقفها.
    /// </summary>
    public const string DailyReviewThresholdQuantity = "Complimentary.DailyReviewThresholdQuantity";
}

public sealed record RecordComplimentaryIssueCommand(
    Guid ProductId,
    Guid ProductUnitId,
    Guid BranchId,
    decimal Quantity,
    string? Reason,
    // صنف متتبَّع دفعات: null = أقرب صلاحية أولًا (OutgoingBatchAllocation).
    Guid? ProductBatchId = null,
    // مفتاح المحاولة (§3.2): بينحفظ بـStockMovement.ReferenceId، فإعادة الإرسال بعد انقطاع ما بتخصم المخزون مرتين.
    Guid? ClientRequestId = null);

public sealed record RecordComplimentaryIssueResponse(Guid StockMovementId, decimal QuantityBase, bool FlaggedForReview);

/// <summary>
/// "ضيافة" — بضاعة خرجت من المخزون بلا أي قيد مالي كإيراد. لا كيان
/// منفصل — StockMovement نفسه هو السجل الكامل.
///
/// "سماح مع مراجعة": بنجمع كل عمليات الضيافة لنفس المنتج (بكل الفروع)
/// خلال آخر 24 ساعة + العملية الحالية؛ لو المجموع تجاوز
/// DailyReviewThresholdQuantity، العملية تنجح زي العادة بس تُعلَّم
/// NeedsReview=true. لا رفض، لا تعطيل — بس إشارة للإدارة.
/// </summary>
public sealed class RecordComplimentaryIssueHandler
{
    private readonly IApplicationDbContext _context;
    private readonly IStockOperations _stockOperations;
    private readonly ITransactionalExecutor _transactionalExecutor;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ISettingsProvider _settingsProvider;
    private readonly INotificationDispatcher _notificationDispatcher;

    public RecordComplimentaryIssueHandler(
        IApplicationDbContext context,
        IStockOperations stockOperations,
        ITransactionalExecutor transactionalExecutor,
        ICurrentUserContext currentUser,
        IDateTimeProvider dateTimeProvider,
        ISettingsProvider settingsProvider,
        INotificationDispatcher notificationDispatcher)
    {
        _notificationDispatcher = notificationDispatcher;
        _context = context;
        _stockOperations = stockOperations;
        _transactionalExecutor = transactionalExecutor;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
        _settingsProvider = settingsProvider;
    }

    public async Task<Result<RecordComplimentaryIssueResponse>> HandleAsync(
        RecordComplimentaryIssueCommand command, CancellationToken cancellationToken)
    {
        if (!MoneyInputPolicy.IsStorableQuantity(command.Quantity))
        {
            return Result.Failure<RecordComplimentaryIssueResponse>(
                Error.Validation("Complimentary.QuantityMustBePositive", "الكمية يجب أن تكون موجبة."));
        }

        if (await FindReplayAsync(command, cancellationToken) is { } earlier)
        {
            return Result.Success(earlier);
        }

        var productUnit = await _context.ProductUnits
            .FirstOrDefaultAsync(u => u.Id == command.ProductUnitId && u.ProductId == command.ProductId, cancellationToken);

        if (productUnit is null)
        {
            return Result.Failure<RecordComplimentaryIssueResponse>(
                Error.NotFound("Complimentary.UnitNotFound", "وحدة المنتج المحددة غير موجودة."));
        }

        var isAllowed = await _context.Products.AsNoTracking()
            .Where(p => p.Id == command.ProductId)
            .Select(p => p.IsComplimentaryAllowed)
            .FirstOrDefaultAsync(cancellationToken);

        if (!isAllowed)
        {
            return Result.Failure<RecordComplimentaryIssueResponse>(
                Error.BusinessRule("Complimentary.NotAllowedForProduct", "هذا المنتج غير مُفعَّل للضيافة — فعّله من دليل الأصناف أولًا."));
        }

        if (command.ProductBatchId is { } requestedBatchId
            && !await OutgoingBatchAllocation.BatchBelongsAsync(_context, requestedBatchId, command.ProductId, command.BranchId, cancellationToken))
        {
            return Result.Failure<RecordComplimentaryIssueResponse>(
                Error.Validation("Complimentary.BatchMismatch", "الدفعة المختارة مش لهالصنف بهالفرع."));
        }

        var userId = _currentUser.UserId
            ?? throw new InvalidOperationException("لا يمكن تسجيل ضيافة بلا هوية مستخدم مصادَق عليها.");

        var quantityBase = command.Quantity * productUnit.ConversionFactorToBase;
        var occurredAtUtc = _dateTimeProvider.UtcNow;

        var threshold = await _settingsProvider.GetDecimalAsync(
            ComplimentarySettingsKeys.DailyReviewThresholdQuantity, defaultValue: 10m, cancellationToken);

        var since = occurredAtUtc.AddHours(-24);
        var alreadyRecorded = false;

        var result = await _transactionalExecutor.ExecuteAsync<RecordComplimentaryIssueResponse>(async ct =>
        {
            var allocation = await OutgoingBatchAllocation.AllocateAsync(
                _context, command.ProductId, command.BranchId, command.ProductBatchId, quantityBase, ct);
            var referenceId = command.ClientRequestId ?? Guid.NewGuid();
            var batches = new List<(Guid? BatchId, decimal Quantity)>();

            foreach (var (batchId, batchQuantity) in allocation)
            {
                var outcome = await _stockOperations.TryDecreaseAsync(
                    command.ProductId, command.BranchId, batchId, batchQuantity, allowNegative: true, ct);

                if (outcome == StockDecrementOutcome.Failed)
                {
                    return Result.Failure<RecordComplimentaryIssueResponse>(
                        Error.BusinessRule("Complimentary.InsufficientStock", "المخزون غير كافٍ لهذا المنتج بهذا الفرع."));
                }

                batches.Add((batchId, batchQuantity));
            }

            // بعد الخصم عمدًا: صف المخزون مقفول هلق، فالعمليات المتزامنة على نفس الصنف بتستنى بعض وكل وحدة بتشوف اللي قبلها
            // (كانت بتنحسب قبل المعاملة، فـ6 عمليات سوا بيتجاوزوا الحد بلا ولا علامة - انمسك 23/12/2026).
            if (await FindReplayAsync(command, ct) is not null)
            {
                alreadyRecorded = true;
                return Result.Failure<RecordComplimentaryIssueResponse>(Error.Conflict("Complimentary.AlreadyRecorded", "هاي العملية انسجّلت قبل."));
            }

            var recentQuantity = await _context.StockMovements.AsNoTracking()
                .Where(m => m.ProductId == command.ProductId
                    && m.MovementType == MovementType.ComplimentaryOut
                    && m.OccurredAtUtc >= since)
                .SumAsync(m => m.QuantityBase, ct);
            var needsReview = (recentQuantity + quantityBase) > threshold;

            var movements = new List<StockMovement>();
            foreach (var (batchId, batchQuantity) in batches)
            {
                movements.Add(new StockMovement(
                    command.ProductId,
                    command.BranchId,
                    command.ProductUnitId,
                    batchId,
                    batchQuantity,
                    MovementType.ComplimentaryOut,
                    reason: command.Reason,
                    occurredAtUtc,
                    userId,
                    StockMovementReferenceType.ManualAdjustment,
                    referenceId,
                    needsReview: needsReview));
            }

            _context.StockMovements.AddRange(movements);
            await _context.SaveChangesAsync(ct);

            return Result.Success(new RecordComplimentaryIssueResponse(movements[0].Id, quantityBase, needsReview));
        }, cancellationToken);

        if (alreadyRecorded && await FindReplayAsync(command, cancellationToken) is { } replay)
        {
            return Result.Success(replay);
        }

        // فوق الحد اليومي = بينبّه فورًا (مش بس بقائمة المراجعات)، "سماح مع مراجعة" §1.6 - العملية
        // نجحت، بس خروج بضاعة بلا بيع بكمية كبيرة هو باب سرقة لازم صاحب المحل يشوفه.
        if (result.IsSuccess && result.Value.FlaggedForReview)
        {
            var productName = await AlertText.ProductNameAsync(_context, command.ProductId, cancellationToken);
            var branchName = await AlertText.BranchNameAsync(_context, command.BranchId, cancellationToken);
            var actor = await AlertText.UserNameAsync(_context, _currentUser.UserId, cancellationToken);
            await _notificationDispatcher.NotifyAsync(
                $"ضيافة فوق الحد اليومي — {productName}",
                $"الفرع: {branchName}\nسجّلها: {actor}\nالكمية: {result.Value.QuantityBase:0.###} (مجموع آخر 24 ساعة تجاوز الحد {threshold:0.###})" +
                (string.IsNullOrWhiteSpace(command.Reason) ? "" : $"\nملاحظة: {command.Reason}"),
                cancellationToken,
                NotificationSeverity.Warning,
                link: "/reviews");
        }

        return result;
    }

    /// <summary>نفس المفتاح انسجّل قبل = نفس النتيجة الأصلية، بلا خصم تاني.</summary>
    private async Task<RecordComplimentaryIssueResponse?> FindReplayAsync(RecordComplimentaryIssueCommand command, CancellationToken cancellationToken)
    {
        if (command.ClientRequestId is not { } requestId)
        {
            return null;
        }

        var movements = await _context.StockMovements.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.ReferenceType == StockMovementReferenceType.ManualAdjustment && m.ReferenceId == requestId
                && m.MovementType == MovementType.ComplimentaryOut && m.ProductId == command.ProductId && m.BranchId == command.BranchId)
            .Select(m => new { m.Id, m.QuantityBase, m.NeedsReview })
            .ToListAsync(cancellationToken);
        return movements.Count == 0
            ? null
            : new RecordComplimentaryIssueResponse(movements[0].Id, movements.Sum(m => m.QuantityBase), movements.Any(m => m.NeedsReview));
    }
}