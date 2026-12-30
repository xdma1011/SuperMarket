using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Common.Costing;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.Common;
using SupermarketSystem.Domain.Inventory;
using SupermarketSystem.Domain.Purchasing;

namespace SupermarketSystem.Application.Purchasing.CompletePurchaseInvoice;

public sealed record CompletePurchaseInvoiceItemDto(
    Guid ProductId,
    Guid ProductUnitId,
    decimal Quantity,
    decimal UnitCost,
    // Receive into an already-existing batch. Mutually exclusive with NewBatchNumber.
    Guid? ExistingProductBatchId,
    // Create a new batch as part of this receipt. Mutually exclusive with ExistingProductBatchId.
    string? NewBatchNumber,
    DateOnly? NewBatchExpiryDate);

public sealed record CompletePurchaseInvoiceCommand(
    Guid BranchId,
    Guid SupplierId,
    string? SupplierInvoiceReference,
    IReadOnlyList<CompletePurchaseInvoiceItemDto> Items,
    // مراجع صور محفوظة مسبقًا عبر POST /purchase-invoices/extract-from-image
    // (قراءة الفاتورة بالذكاء الاصطناعي ترفع الصورة وتحفظها كـWebP قبل ما
    // يصير عندنا فاتورة أصلًا — هذا الحقل يربط الصور المحفوظة تلك بالفاتورة
    // فعليًا وقت إتمامها). اختياري تمامًا — الإدخال اليدوي العادي بلا صور
    // يضل يشتغل بلا أي تغيير.
    IReadOnlyList<string>? ImageReferences = null,
    // تاريخ استحقاق دفعة المورد - اختياري تمامًا، يغذّي تقرير
    // "تنبيه استحقاق دفعة مورد" (GetSupplierPaymentDueQuery) لاحقًا.
    DateOnly? DueDate = null,
    // مفتاح المحاولة (§3.2): بيصير هو نفسه رقم الفاتورة (Id)، فإعادة الإرسال بعد انقطاع ما بتضاعف المخزون ودين المورد.
    Guid? ClientRequestId = null);

public sealed record CompletePurchaseInvoiceResponse(Guid PurchaseInvoiceId, string InvoiceNumber, decimal TotalAmount);

/// <summary>
/// رصيد افتتاحي (بضاعة موجودة قبل تشغيل النظام، بتكلفتها) - بلا مورد ولا دين ولا دفعات. مسار داخلي منفصل عن
/// <see cref="CompletePurchaseInvoiceCommand"/> عمدًا (مش علم بطلب الشراء): صلاحية Purchasing.Create لحالها ما بتكفي، وإلا موظف مشتريات
/// كان يضيف مخزون وهمي بتكلفة يخفي فيه عجز. الـendpoint بيطلب Finance.Manage (صاحب المحل).
/// </summary>
public sealed record RecordOpeningBalanceCommand(
    Guid BranchId,
    IReadOnlyList<CompletePurchaseInvoiceItemDto> Items,
    string? Note = null,
    Guid? ClientRequestId = null);

public static class CompletePurchaseInvoiceValidator
{
    public static Error? Validate(CompletePurchaseInvoiceCommand command, bool requireSupplier = true)
    {
        if (command.BranchId == Guid.Empty)
        {
            return Error.Validation("PurchaseInvoice.BranchRequired", "اختار الفرع.");
        }

        if (requireSupplier && command.SupplierId == Guid.Empty)
        {
            return Error.Validation("PurchaseInvoice.SupplierRequired", "اختار المورد.");
        }

        if (command.Items.Count == 0)
        {
            return Error.Validation("PurchaseInvoice.ItemsRequired", "ضيف صنف واحد عالأقل.");
        }

        if (command.DueDate is { Year: < 2000 or > 2100 })
        {
            return Error.Validation("PurchaseInvoice.DueDateInvalid", "تاريخ الاستحقاق مش صحيح.");
        }

        foreach (var item in command.Items)
        {
            if (item.NewBatchExpiryDate is { Year: < 2000 or > 2100 })
            {
                return Error.Validation("PurchaseInvoice.BatchExpiryInvalid", "تاريخ انتهاء الدفعة مش صحيح.");
            }

            if (item.ProductId == Guid.Empty || item.ProductUnitId == Guid.Empty)
            {
                return Error.Validation("PurchaseInvoice.ItemProductRequired", "كل سطر لازم يكون فيه صنف ووحدة.");
            }

            if (!MoneyInputPolicy.IsStorableQuantity(item.Quantity))
            {
                return Error.Validation("PurchaseInvoice.ItemQuantityInvalid", "الكمية بكل سطر لازم تكون أكبر من صفر.");
            }

            if (item.UnitCost < 0)
            {
                return Error.Validation("PurchaseInvoice.ItemUnitCostInvalid", "تكلفة الوحدة ما بيصير تكون بالسالب.");
            }

            if (item.ExistingProductBatchId is not null && !string.IsNullOrWhiteSpace(item.NewBatchNumber))
            {
                return Error.Validation(
                    "PurchaseInvoice.AmbiguousBatch",
                    "اختار دفعة موجودة أو اكتب رقم دفعة جديدة، مش التنتين.");
            }
        }

        return null;
    }
}

/// <summary>
/// The first atomic, inventory-affecting transaction in the system:
/// reserves the invoice number, records the purchase, and — in the SAME
/// SaveChangesAsync call — writes one StockMovement (PurchaseIn) and
/// increases Stock per item. Architecture Review §11/§12: PurchaseInvoice +
/// Items + StockMovement + Stock increment must commit together or not at
/// all; a single SaveChangesAsync is exactly that (EF Core wraps one call in
/// one implicit transaction covering every tracked change).
///
/// زيادة المخزون بـIStockOperations.IncreaseAsync (UPDATE ذري) وبترتيب قفل البيع نفسه (صنف ← دفعة)، قبل حفظ الفاتورة بنفس
/// المعاملة: الزيادة المتتبَّعة (Stock.Increase) كانت توقع بتعارض RowVersion لو صار بيع لنفس الصنف باللحظة نفسها. دفعة جديدة = صف
/// مخزون جديد ما حدا بينافس عليه، فبينضاف متتبَّع مع الدفعة.
///
/// Invoice number reservation is NOT wrapped in the same transaction as the
/// rest of this method, deliberately: DocumentNumberGenerator commits its
/// reservation immediately and independently. If everything after it fails,
/// the reserved number is burned — a gap, never reused — which is the
/// explicitly accepted behaviour from Architecture Review §4, identical to
/// how a SQL Server IDENTITY/SEQUENCE behaves on a rolled-back transaction.
/// </summary>
public sealed class CompletePurchaseInvoiceHandler
{
    private readonly IApplicationDbContext _context;
    private readonly IDocumentNumberGenerator _documentNumberGenerator;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ISettingsProvider _settingsProvider;
    private readonly INotificationDispatcher _notificationDispatcher;
    private readonly IStockOperations _stockOperations;
    private readonly ITransactionalExecutor _transactionalExecutor;
    private readonly ICatalogVersionService _catalogVersionService;

    public CompletePurchaseInvoiceHandler(
        IApplicationDbContext context,
        IDocumentNumberGenerator documentNumberGenerator,
        ICurrentUserContext currentUser,
        IDateTimeProvider dateTimeProvider,
        ISettingsProvider settingsProvider,
        INotificationDispatcher notificationDispatcher,
        IStockOperations stockOperations,
        ITransactionalExecutor transactionalExecutor,
        ICatalogVersionService catalogVersionService)
    {
        _stockOperations = stockOperations;
        _transactionalExecutor = transactionalExecutor;
        _catalogVersionService = catalogVersionService;
        _notificationDispatcher = notificationDispatcher;
        _context = context;
        _documentNumberGenerator = documentNumberGenerator;
        _currentUser = currentUser;
        _dateTimeProvider = dateTimeProvider;
        _settingsProvider = settingsProvider;
    }

    public Task<Result<CompletePurchaseInvoiceResponse>> HandleAsync(
        CompletePurchaseInvoiceCommand command,
        CancellationToken cancellationToken) =>
        HandleCoreAsync(command, isOpeningBalance: false, cancellationToken);

    /// <summary>رصيد افتتاحي: نفس مسار الشراء (مخزون + حركة + دفعة/تكلفة) بس بلا مورد، وبتنبيه "مهم" دايمًا.</summary>
    public Task<Result<CompletePurchaseInvoiceResponse>> HandleOpeningBalanceAsync(
        RecordOpeningBalanceCommand command,
        CancellationToken cancellationToken) =>
        HandleCoreAsync(
            new CompletePurchaseInvoiceCommand(command.BranchId, Guid.Empty, command.Note, command.Items, ClientRequestId: command.ClientRequestId),
            isOpeningBalance: true,
            cancellationToken);

    private async Task<Result<CompletePurchaseInvoiceResponse>> HandleCoreAsync(
        CompletePurchaseInvoiceCommand command,
        bool isOpeningBalance,
        CancellationToken cancellationToken)
    {
        var validationError = CompletePurchaseInvoiceValidator.Validate(command, requireSupplier: !isOpeningBalance);
        if (validationError is not null)
        {
            return Result.Failure<CompletePurchaseInvoiceResponse>(validationError);
        }

        if (!_currentUser.IsCrossBranchAccessAllowed && _currentUser.BranchId != command.BranchId)
        {
            return Result.Failure<CompletePurchaseInvoiceResponse>(
                Error.Forbidden("PurchaseInvoice.BranchNotAllowed", "ما بتقدر تسجّل مشتريات على فرع غير فرعك."));
        }

        if (command.ClientRequestId is { } requestId)
        {
            var replay = await _context.PurchaseInvoices.AsNoTracking()
                .Where(p => p.Id == requestId && p.BranchId == command.BranchId)
                .Select(p => new CompletePurchaseInvoiceResponse(p.Id, p.InvoiceNumber, p.TotalAmount))
                .FirstOrDefaultAsync(cancellationToken);
            if (replay is not null)
            {
                return Result.Success(replay);
            }
        }

        var branchExists = await _context.Branches.AsNoTracking().AnyAsync(b => b.Id == command.BranchId, cancellationToken);
        if (!branchExists)
        {
            return Result.Failure<CompletePurchaseInvoiceResponse>(
                Error.NotFound("PurchaseInvoice.BranchNotFound", "الفرع مش موجود."));
        }

        var supplierExists = isOpeningBalance
            || await _context.Suppliers.AsNoTracking().AnyAsync(s => s.Id == command.SupplierId, cancellationToken);
        if (!supplierExists)
        {
            return Result.Failure<CompletePurchaseInvoiceResponse>(
                Error.NotFound("PurchaseInvoice.SupplierNotFound", "المورد مش موجود."));
        }

        // --- Resolve and validate every product/unit/batch referenced, up front ---

        var productIds = command.Items.Select(i => i.ProductId).Distinct().ToList();
        var products = await _context.Products
            .AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.IsBatchTracked })
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        var missingProduct = productIds.FirstOrDefault(id => !products.ContainsKey(id));
        if (missingProduct != default)
        {
            return Result.Failure<CompletePurchaseInvoiceResponse>(
                Error.NotFound("PurchaseInvoice.ProductNotFound", "في صنف بالفاتورة مش موجود."));
        }

        var unitIds = command.Items.Select(i => i.ProductUnitId).Distinct().ToList();
        var units = await _context.ProductUnits
            .AsNoTracking()
            .Where(u => unitIds.Contains(u.Id))
            .Select(u => new { u.Id, u.ProductId, u.ConversionFactorToBase })
            .ToDictionaryAsync(u => u.Id, cancellationToken);

        foreach (var item in command.Items)
        {
            if (!units.TryGetValue(item.ProductUnitId, out var unit))
            {
                return Result.Failure<CompletePurchaseInvoiceResponse>(
                    Error.NotFound("PurchaseInvoice.UnitNotFound", "في وحدة بالفاتورة مش موجودة."));
            }

            if (unit.ProductId != item.ProductId)
            {
                return Result.Failure<CompletePurchaseInvoiceResponse>(
                    Error.Validation(
                        "PurchaseInvoice.UnitProductMismatch",
                        "في وحدة بالفاتورة مش تابعة لصنفها."));
            }
        }

        var existingBatchIds = command.Items
            .Where(i => i.ExistingProductBatchId is not null)
            .Select(i => i.ExistingProductBatchId!.Value)
            .Distinct()
            .ToList();

        var existingBatches = existingBatchIds.Count == 0
            ? new Dictionary<Guid, ProductBatch>()
            : await _context.ProductBatches.AsNoTracking()
                .Where(b => existingBatchIds.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, cancellationToken);

        foreach (var item in command.Items)
        {
            var product = products[item.ProductId];

            if (item.ExistingProductBatchId is { } existingBatchId)
            {
                if (!existingBatches.TryGetValue(existingBatchId, out var batch))
                {
                    return Result.Failure<CompletePurchaseInvoiceResponse>(
                        Error.NotFound("PurchaseInvoice.BatchNotFound", "الدفعة مش موجودة."));
                }

                if (batch.ProductId != item.ProductId || batch.BranchId != command.BranchId)
                {
                    return Result.Failure<CompletePurchaseInvoiceResponse>(
                        Error.Validation(
                            "PurchaseInvoice.BatchMismatch",
                            "الدفعة المختارة مش لهالصنف بهالفرع."));
                }
            }
            else if (product.IsBatchTracked && string.IsNullOrWhiteSpace(item.NewBatchNumber))
            {
                return Result.Failure<CompletePurchaseInvoiceResponse>(
                    Error.Validation(
                        "PurchaseInvoice.BatchRequired",
                        "في صنف متتبَّع بالدفعات: اختار دفعة موجودة أو اكتب رقم دفعة جديدة."));
            }
            else if (!product.IsBatchTracked && (item.ExistingProductBatchId is not null || !string.IsNullOrWhiteSpace(item.NewBatchNumber)))
            {
                return Result.Failure<CompletePurchaseInvoiceResponse>(
                    Error.Validation(
                        "PurchaseInvoice.BatchNotApplicable",
                        "في صنف مش متتبَّع بالدفعات، فما بينحدد إله دفعة."));
            }
        }

        // --- "سماح مع مراجعة": سعر أعلى بنسبة ملحوظة عن متوسط آخر 5 عمليات
        // شراء لنفس المنتج يُعلَّم للمراجعة، بلا ما يوقف الفاتورة إطلاقًا
        // (CLAUDE.md §1.6). صنف جديد بلا تاريخ شراء = صفر مقارنة ممكنة،
        // فما في تعليم بالتأكيد (مش "نسمح بحذر"، فعليًا ولا معنى للمقارنة).

        var priceThresholdPercent = await _settingsProvider.GetDecimalAsync(
            PurchasingPolicyKeys.PriceIncreaseWarningThresholdPercent, 15m, cancellationToken);

        var averageRecentCostByProduct = new Dictionary<Guid, decimal>();
        // الرصيد الافتتاحي أول تكلفة معروفة للصنف - ما في "معتاد" نقارنه فيه.
        foreach (var productId in isOpeningBalance ? new List<Guid>() : productIds)
        {
            // تكلفة الحبة (الوحدة الأساسية) - كانت تقارن سعر كرتونة بسعر حبة، فشراء بالكرتونة بعد الحبة كان دايمًا
            // "أعلى من المعتاد" (إنذار كاذب + مراجعة). راجع PurchaseCostBasis.
            var recentCosts = await (
                from item in _context.PurchaseInvoiceItems.AsNoTracking()
                join invoice in _context.PurchaseInvoices.AsNoTracking() on item.PurchaseInvoiceId equals invoice.Id
                join unit in _context.ProductUnits.AsNoTracking() on item.ProductUnitId equals unit.Id
                where item.ProductId == productId && unit.ConversionFactorToBase > 0 && item.UnitCost > 0 // هدية المورد (ببلاش) مش سعر معتاد
                orderby invoice.CreatedAtUtc descending
                select item.UnitCost / unit.ConversionFactorToBase)
                .Take(5)
                .ToListAsync(cancellationToken);

            if (recentCosts.Count > 0)
            {
                averageRecentCostByProduct[productId] = recentCosts.Average();
            }
        }

        // --- Reserve the invoice number (own independent commit — see class remarks) ---

        var invoiceNumber = await _documentNumberGenerator.GetNextNumberAsync(
            command.BranchId, DocumentType.PurchaseInvoice, cancellationToken);

        // --- Build the aggregate + its inventory effects, all in one graph ---

        var purchaseInvoice = isOpeningBalance
            ? Domain.Purchasing.PurchaseInvoice.CreateOpeningBalance(command.BranchId, invoiceNumber, command.SupplierInvoiceReference, command.ClientRequestId)
            : new Domain.Purchasing.PurchaseInvoice(
                command.BranchId, command.SupplierId, invoiceNumber, command.SupplierInvoiceReference, command.DueDate, command.ClientRequestId);

        var actorUserId = _currentUser.UserId ?? Domain.Identity.User.SystemUserId;
        var occurredAtUtc = _dateTimeProvider.UtcNow;
        var stockIncreases = new Dictionary<(Guid ProductId, Guid? ProductBatchId), decimal>();
        var newStockMovements = new List<StockMovement>();
        var batchReceipts = new List<(Guid BatchId, decimal Quantity, decimal UnitCost)>();
        var shelfReceipts = new List<(Guid ProductId, decimal Quantity, decimal UnitCost)>();
        var highPricedItems = new List<(Guid ProductId, decimal UnitCost, decimal AverageCost)>();

        foreach (var itemDto in command.Items)
        {
            var unit = units[itemDto.ProductUnitId];

            // تكلفة الحبة - ProductBatch.UnitCost بيتعامل معه بكل مكان كتكلفة وحدة أساسية (كانت تنحفظ بسعر الكرتونة).
            var baseUnitCost = PurchaseCostBasis.ToBaseUnitCost(itemDto.UnitCost, unit.ConversionFactorToBase);

            // Normalized to the product's base unit (Architecture Review
            // §12) so StockMovement/Stock stay consistent regardless of
            // which unit this line was purchased in.
            var quantityBase = itemDto.Quantity * unit.ConversionFactorToBase;

            Guid? productBatchId = itemDto.ExistingProductBatchId;
            var isNewBatch = false;
            if (productBatchId is { } receivedBatchId)
            {
                batchReceipts.Add((receivedBatchId, quantityBase, baseUnitCost));
            }

            if (productBatchId is null && !string.IsNullOrWhiteSpace(itemDto.NewBatchNumber))
            {
                var newBatch = new ProductBatch(
                    itemDto.ProductId, command.BranchId, itemDto.NewBatchNumber, itemDto.NewBatchExpiryDate, baseUnitCost);
                _context.ProductBatches.Add(newBatch);
                productBatchId = newBatch.Id;
                isNewBatch = true;
            }

            if (productBatchId is null)
            {
                shelfReceipts.Add((itemDto.ProductId, quantityBase, baseUnitCost));
            }

            var needsReview = averageRecentCostByProduct.TryGetValue(itemDto.ProductId, out var averageRecentCost)
                && baseUnitCost > averageRecentCost * (1 + priceThresholdPercent / 100m);

            var invoiceItem = purchaseInvoice.AddItem(
                itemDto.ProductId, itemDto.ProductUnitId, productBatchId, itemDto.Quantity, itemDto.UnitCost, needsReview);
            if (needsReview)
            {
                highPricedItems.Add((itemDto.ProductId, baseUnitCost, averageRecentCost));
            }

            if (isNewBatch)
            {
                var newStock = new Stock(itemDto.ProductId, command.BranchId, productBatchId);
                newStock.Increase(quantityBase);
                _context.Stocks.Add(newStock);
            }
            else
            {
                var key = (itemDto.ProductId, productBatchId);
                stockIncreases[key] = stockIncreases.GetValueOrDefault(key) + quantityBase;
            }

            newStockMovements.Add(new StockMovement(
                itemDto.ProductId,
                command.BranchId,
                itemDto.ProductUnitId,
                productBatchId,
                quantityBase,
                MovementType.PurchaseIn,
                reason: null,
                occurredAtUtc,
                actorUserId,
                StockMovementReferenceType.PurchaseInvoiceItem,
                invoiceItem.Id));
        }

        // ربط أي صور محفوظة مسبقًا (من مسار قراءة الفاتورة بالذكاء
        // الاصطناعي) — AddImage موجودة أصلًا بالـDomain من Phase C، بلا
        // أي تعديل عليها؛ هذا استخدام إضافي لها، لا ميزة جديدة بالـDomain.
        foreach (var imageReference in command.ImageReferences ?? Array.Empty<string>())
        {
            purchaseInvoice.AddImage(imageReference);
        }

        purchaseInvoice.MarkReceived();

        _context.PurchaseInvoices.Add(purchaseInvoice);
        _context.StockMovements.AddRange(newStockMovements);

        var touchesBatches = newStockMovements.Any(m => m.ProductBatchId is not null);
        var saved = await _transactionalExecutor.ExecuteAsync<bool>(async ct =>
        {
            foreach (var ((productId, batchId), quantity) in stockIncreases.OrderBy(s => s.Key.ProductId).ThenBy(s => s.Key.ProductBatchId))
            {
                await _stockOperations.IncreaseAsync(productId, command.BranchId, batchId, quantity, ct);
            }

            await BatchCostBlender.ApplyAsync(_context, batchReceipts, occurredAtUtc, ct);
            await ShelfCostRecorder.ApplyAsync(_context, command.BranchId, shelfReceipts, occurredAtUtc, ct);
            await _context.SaveChangesAsync(ct);

            // الكاشير بيعرف الدفعات من مزامنة الكتالوج، وما بيزامن إلا لو تغيّر رقم النسخة - بلاها الدفعة الجديدة ما بتنباع.
            if (touchesBatches)
            {
                await _catalogVersionService.IncrementVersionAsync(ct);
            }

            return Result.Success(true);
        }, cancellationToken);
        if (saved.IsFailure)
        {
            return Result.Failure<CompletePurchaseInvoiceResponse>(saved.Error!);
        }

        // رصيد افتتاحي: بيزيد مخزون بتكلفة بلا مورد، فهو بالضبط الطريقة اللي بتخفي عجز لو اتساء استعمالها - تنبيه "مهم" دايمًا (§1.6: سماح مع تعليم).
        if (isOpeningBalance)
        {
            var userName = await AlertText.UserNameAsync(_context, _currentUser.UserId, cancellationToken);
            var branchName = await AlertText.BranchNameAsync(_context, command.BranchId, cancellationToken);
            await _notificationDispatcher.NotifyAsync(
                $"تم إدخال رصيد افتتاحي — {purchaseInvoice.InvoiceNumber}",
                $"الفرع: {branchName}\nالمستخدم: {userName}\nعدد الأصناف: {command.Items.Count}\nالقيمة بالتكلفة: {purchaseInvoice.TotalAmount:0.000} د.أ",
                cancellationToken,
                NotificationSeverity.Warning,
                link: "/purchases");

            return Result.Success(new CompletePurchaseInvoiceResponse(purchaseInvoice.Id, purchaseInvoice.InvoiceNumber, purchaseInvoice.TotalAmount));
        }

        // سعر شراء أعلى بشكل ملحوظ من المعتاد - ممكن غلط إدخال، وممكن تواطؤ مع مورد (فاتورة
        // مضخّمة). كان بيطلع بقائمة المراجعات بس؛ هلق بينبّه فورًا كمان.
        if (highPricedItems.Count > 0)
        {
            var lines = new List<string>();
            foreach (var (productId, unitCost, averageCost) in highPricedItems)
            {
                var productName = await AlertText.ProductNameAsync(_context, productId, cancellationToken);
                lines.Add($"- {productName}: {unitCost:0.000} للحبة (المعتاد {averageCost:0.000})");
            }

            var supplierName = await _context.Suppliers.AsNoTracking()
                .Where(s => s.Id == command.SupplierId).Select(s => s.Name).FirstOrDefaultAsync(cancellationToken) ?? "مورد غير معروف";
            await _notificationDispatcher.NotifyAsync(
                $"سعر شراء أعلى من المعتاد — {purchaseInvoice.InvoiceNumber}",
                $"المورد: {supplierName}\n" + string.Join("\n", lines),
                cancellationToken,
                NotificationSeverity.Warning,
                link: "/purchases");
        }

        return Result.Success(new CompletePurchaseInvoiceResponse(purchaseInvoice.Id, purchaseInvoice.InvoiceNumber, purchaseInvoice.TotalAmount));
    }
}
