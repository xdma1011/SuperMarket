using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Ordering.Deliveries;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Sales.CompleteSale;
using SupermarketSystem.Domain.Customers;
using SupermarketSystem.Domain.Ordering;
using SupermarketSystem.Domain.Sales;

namespace SupermarketSystem.Application.Ordering.CompleteOrder;

public sealed record CompleteOrderPaymentDto(Guid PaymentMethodId, decimal Amount, string? ExternalReference);

/// <summary>
/// لحظة التسليم الفعلية والكاش يترجع (Cash on Delivery) - هون بس
/// تُنشأ الفاتورة الحقيقية وينخصم المخزون. أسطر الطلب تُنقَل *كما هي*
/// بلا تعديل (قرار صاحب المشروع - تعديل أصناف بيبطّئ العملية)، عدا
/// اختيار الدفعة (Batch) للأصناف المتتبَّعة - يُحسَم هون تلقائيًا
/// (أقرب صلاحية أولًا) لأنه الزبون/الطلب الأصلي ما بيعرف رقم الدفعة
/// أصلًا.
///
/// طلب واحد = فاتورة وحدة: مفتاح البيعة هو رقم الطلب نفسه (مش ClientRequestId اللي بيولّده كل جهاز)، فالسائق والكاشير لو سكّروا نفس
/// الطلب سوا التاني بياخد نفس الفاتورة. وتسكير الطلب نفسه UPDATE شرطي (Accepted ← Completed): اللي بيسبق بس بيصرف الكوبون وبيضيف النقاط.
/// </summary>
public sealed record CompleteOrderCommand(Guid OrderId, IReadOnlyList<CompleteOrderPaymentDto> Payments, Guid ClientRequestId,
    // الكاش اللي سلّمه السائق (ثمن الطلب + الفكة). null = كامل. بلا سائق ما إلها معنى.
    decimal? ReceivedCash = null);

public sealed class CompleteOrderHandler
{
    private readonly IApplicationDbContext _context;
    private readonly CompleteSaleHandler _completeSaleHandler;
    private readonly ICustomerPushNotifier _pushNotifier;
    private readonly ISettingsProvider _settingsProvider;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ITransactionalExecutor _transactionalExecutor;
    private readonly ICurrentUserContext _currentUser;
    private readonly INotificationDispatcher _notificationDispatcher;

    public CompleteOrderHandler(
        IApplicationDbContext context,
        CompleteSaleHandler completeSaleHandler,
        ICustomerPushNotifier pushNotifier,
        ISettingsProvider settingsProvider,
        IDateTimeProvider dateTimeProvider,
        ITransactionalExecutor transactionalExecutor,
        ICurrentUserContext currentUser,
        INotificationDispatcher notificationDispatcher)
    {
        _currentUser = currentUser;
        _notificationDispatcher = notificationDispatcher;
        _transactionalExecutor = transactionalExecutor;
        _context = context;
        _completeSaleHandler = completeSaleHandler;
        _pushNotifier = pushNotifier;
        _settingsProvider = settingsProvider;
        _dateTimeProvider = dateTimeProvider;
    }

    public async Task<Result<CompleteSaleResponse>> HandleAsync(CompleteOrderCommand command, CancellationToken cancellationToken)
    {
        // Include(Items) إلزامي هون - بدونها order.Items تضل فاضية دائمًا
        // بعد التجسيد (نفس الفخ بالضبط بـGetOrderByIdHandler)، فـsaleItems
        // تحته بتضل فاضية والـCompleteSaleCommand يرفض بـ"Sale.ItemsRequired"
        // لأي طلب عنده أصناف فعلية - كان bug حقيقي يمنع إكمال أي طلب إطلاقًا.
        var order = await _context.Orders
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == command.OrderId, cancellationToken);
        if (order is null)
        {
            return Result.Failure<CompleteSaleResponse>(Error.NotFound("Order.NotFound", $"الطلب '{command.OrderId}' غير موجود."));
        }

        // إعادة إرسال بعد ما ضاع الرد: الطلب مكتمل وفاتورته موجودة = نفس النتيجة، مش "اقبل الطلب أولًا".
        if (order.Status == OrderStatus.Completed && order.ResultingSaleInvoiceId is { } invoiceId)
        {
            var saved = await _context.SaleInvoices.AsNoTracking().FirstOrDefaultAsync(s => s.Id == invoiceId, cancellationToken);
            if (saved is not null)
            {
                return Result.Success(new CompleteSaleResponse(
                    saved.Id, saved.InvoiceNumber, saved.TotalAmount, saved.TotalPaidAmount, WasReplay: true, Array.Empty<string>()));
            }
        }

        if (order.Status != OrderStatus.Accepted)
        {
            return Result.Failure<CompleteSaleResponse>(Error.BusinessRule(
                "Order.NotAccepted", "لازم تقبل الطلب أولًا قبل ما تكمّله."));
        }

        var productIds = order.Items.Select(i => i.ProductId).Distinct().ToList();
        var batchTrackedProducts = await _context.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id) && p.IsBatchTracked)
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);
        var unitIds = order.Items.Select(i => i.ProductUnitId).Distinct().ToList();
        var conversionFactors = await _context.ProductUnits.AsNoTracking()
            .Where(u => unitIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.ConversionFactorToBase, cancellationToken);

        // البيعة انسجّلت قبل بنفس الطلب (انقطاع بين البيع وتسكير الطلب بنسخة أقدم): ما في داعي لدفعة، CompleteSale بيرجّع نفس الفاتورة.
        var existingSale = await _context.SaleInvoices.AsNoTracking().Include(s => s.Items)
            .FirstOrDefaultAsync(s => s.ClientRequestId == order.Id, cancellationToken);
        var alreadySold = existingSale is not null;
        if (existingSale is not null)
        {
            // فاتورة برقم الطلب بس مش إله (ملغاة، أو بيعة تانية انبعتت برقمه) ما بتسكّره.
            var sameItems = existingSale.CustomerId == order.CustomerId
                && existingSale.Items.GroupBy(i => (i.ProductId, i.ProductUnitId)).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity))
                    .OrderBy(x => x.Key).SequenceEqual(
                        order.Items.GroupBy(i => (i.ProductId, i.ProductUnitId)).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity)).OrderBy(x => x.Key));
            if (existingSale.Status == SaleInvoiceStatus.Voided || !sameItems)
            {
                return Result.Failure<CompleteSaleResponse>(Error.Conflict("Order.InvoiceMismatch",
                    $"في فاتورة ({existingSale.InvoiceNumber}) مسجّلة برقم هالطلب بس ملغاة أو أصنافها مختلفة - ألغِها لو مش ملغاة، وارفض الطلب واعمله من جديد."));
            }
        }

        var delivery = await DeliveryCash.OpenAsync(_context, order.Id, cancellationToken);
        var promotions = delivery?.AppliedPromotions is { } json ? JsonSerializer.Deserialize<Dictionary<Guid, Guid>>(json)! : new Dictionary<Guid, Guid>();
        if (delivery is not null)
        {
            var paid = command.Payments.Sum(p => p.Amount);
            if (paid != delivery.AmountDue)
            {
                return Result.Failure<CompleteSaleResponse>(Error.Validation(
                    "Delivery.AmountMismatch", $"الطلب طلع مع {delivery.DriverName} بمبلغ {delivery.AmountDue:0.000} د.أ. حدّث الصفحة."));
            }

            var methodIds = command.Payments.Select(p => p.PaymentMethodId).ToList();
            var cashIds = await _context.PaymentMethods.AsNoTracking().Where(m => methodIds.Contains(m.Id) && m.AffectsCashDrawer).Select(m => m.Id).ToListAsync(cancellationToken);
            var expected = command.Payments.Where(p => cashIds.Contains(p.PaymentMethodId)).Sum(p => p.Amount) + delivery.ChangeFloat;
            try
            {
                delivery.Settle(
                    _currentUser.UserId ?? throw new InvalidOperationException("لا يمكن استلام مصاري سائق بلا هوية مستخدم مصادَق عليها."),
                    _dateTimeProvider.UtcNow, expected, command.ReceivedCash is { } received ? MoneyInputPolicy.Round(received) : expected);
            }
            catch (Domain.Common.DomainException ex)
            {
                return Result.Failure<CompleteSaleResponse>(Error.Validation("Delivery.ReceivedInvalid", ex.Message));
            }
        }

        var saleItems = new List<CompleteSaleItemDto>();
        foreach (var item in order.Items)
        {
            Guid? productBatchId = null;

            if (!alreadySold && batchTrackedProducts.Contains(item.ProductId))
            {
                // أقرب صلاحية أولًا (FEFO) بين الدفعات اللي عندها مخزون فعلي -
                // الطلب الأصلي ما بيحدد دفعة، فهاي أفضل قاعدة افتراضية آمنة.
                // المخزون بالوحدة الأساسية: "كرتونة وحدة" لازم دفعة فيها 12 حبة، مش حبة.
                var neededBase = item.Quantity * conversionFactors.GetValueOrDefault(item.ProductUnitId, 1m);
                var today = DateOnly.FromDateTime(_dateTimeProvider.UtcNow);
                var batches = await (
                    from stock in _context.Stocks.AsNoTracking()
                    join batch in _context.ProductBatches.AsNoTracking() on stock.ProductBatchId equals batch.Id
                    where stock.ProductId == item.ProductId && stock.BranchId == order.BranchId
                          && stock.ProductBatchId != null && stock.QuantityOnHand > 0
                    select new { batch.Id, batch.ExpiryDate, stock.QuantityOnHand })
                    .ToListAsync(cancellationToken);

                // المنتهية بآخر الدور. ما في دفعة وحدة بتكفي (6 + 6 والطلب 10) = الأكبر، ورصيدها بيصير سالب ومعلَّم حسب إعداد البيع
                // بالسالب - كان الطلب يعلق بعد ما انقبل وانقبضت مصاريه. تقسيم السطر على دفعتين بيغيّر حساب العرض والتقريب.
                var earliestBatch = batches.Where(b => b.QuantityOnHand >= neededBase)
                        .OrderBy(b => b.ExpiryDate < today).ThenBy(b => b.ExpiryDate ?? DateOnly.MaxValue).Select(b => (Guid?)b.Id).FirstOrDefault()
                    ?? batches.OrderBy(b => b.ExpiryDate < today).ThenByDescending(b => b.QuantityOnHand).Select(b => (Guid?)b.Id).FirstOrDefault();

                if (earliestBatch is null)
                {
                    return Result.Failure<CompleteSaleResponse>(Error.BusinessRule(
                        "Order.NoBatchAvailable", $"لا توجد دفعة كافية للمنتج '{item.ProductId}' لإكمال الطلب."));
                }

                productBatchId = earliestBatch;
            }

            saleItems.Add(new CompleteSaleItemDto(
                item.ProductId, item.ProductUnitId, item.Quantity, ManualDiscountAmount: 0, productBatchId,
                CatalogVersion: delivery?.CatalogVersion, PromotionId: promotions.TryGetValue(item.ProductId, out var promotionId) ? promotionId : null));
        }

        var salePayments = command.Payments
            .Select(p => new CompleteSalePaymentDto(p.PaymentMethodId, p.Amount, p.ExternalReference, Guid.NewGuid()))
            .ToList();

        var completeSaleCommand = new CompleteSaleCommand(
            order.BranchId, ClientRequestId: order.Id, order.CustomerId,
            InvoiceLevelDiscountAmount: 0, saleItems, salePayments);

        // كوبون محجوز مع الطلب (29/9/2026): الخصم بينحسب على أسعار لحظة التسليم (مش التقديري وقت الطلب) وبينطبق
        // كخصم فاتورة. حد أدنى الطلب انفحص وقت الطلب - تغيّر سعر بعدها ما بيلغي خصم الزبون (سماح).
        var couponRedemption = await _context.CouponRedemptions
            .FirstOrDefaultAsync(r => r.OrderId == order.Id && r.Status == CouponRedemptionStatus.Reserved, cancellationToken);
        Coupon? coupon = couponRedemption is null
            ? null
            : await _context.Coupons.AsNoTracking().FirstOrDefaultAsync(c => c.Id == couponRedemption.CouponId, cancellationToken);
        // طلع مع سائق: الخصم متثبّت من لحظة الطلعة (السائق قبض على أساسه)، حتى لو تعدّل الكوبون وهو بالطريق.
        var couponDiscount = coupon is null ? null : new CouponSaleDiscount(delivery is null ? coupon.DiscountFor : _ => delivery.CouponDiscount);

        var loyaltyEnabled = await _settingsProvider.GetBoolAsync(OrderingPolicyKeys.LoyaltyEnabled, false, cancellationToken);
        var pointsPerUnit = loyaltyEnabled
            ? await _settingsProvider.GetDecimalAsync(OrderingPolicyKeys.LoyaltyPointsPerCurrencyUnit, 0m, cancellationToken)
            : 0m;

        // تسكير الطلب جوّا معاملة البيعة نفسها: يا الاتنين يا ولا واحد. التحديث مشروط بـAccepted، فرفض أو تسكير من جهاز تاني بنفس اللحظة
        // بيخلي البيعة كلها ترجع (مخزون وكاش وفاتورة).
        async Task<Result> CloseOrderAsync(CompleteSaleResponse sale, CancellationToken ct)
        {
            var claimed = await _context.Orders
                .Where(o => o.Id == order.Id && o.Status == OrderStatus.Accepted)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(o => o.Status, OrderStatus.Completed)
                    .SetProperty(o => o.ResultingSaleInvoiceId, sale.SaleInvoiceId), ct);
            if (claimed == 0)
            {
                return Result.Failure(Error.Conflict(
                    "Order.AlreadyClosed", "الطلب تسكّر أو انرفض من جهاز تاني بنفس اللحظة - حدّث القائمة."));
            }

            // طلع مع سائق بعد ما بلّشنا: لا بنسكّره وطلعته مفتوحة.
            if (delivery is null && await _context.OrderDeliveries.AnyAsync(d => d.OrderId == order.Id && d.Status == OrderDeliveryStatus.Out, ct))
            {
                return Result.Failure(Error.Conflict("Delivery.AlreadyOut", "الطلب طلع مع سائق بنفس اللحظة. حدّث الصفحة."));
            }

            if (couponRedemption is not null && couponDiscount is not null)
            {
                // إعادة إرسال (البيعة انسجّلت قبل وانقطع الطلب قبل ما يتسكّر): الخصم = خصم الفاتورة المحفوظ.
                var appliedDiscount = sale.WasReplay
                    ? await _context.SaleInvoices.AsNoTracking()
                        .Where(s => s.Id == sale.SaleInvoiceId).Select(s => s.DiscountAmountSnapshot).FirstOrDefaultAsync(ct)
                    : couponDiscount.AppliedAmount;
                couponRedemption.Redeem(sale.SaleInvoiceId, appliedDiscount, _dateTimeProvider.UtcNow);
            }

            var earnedPoints = (int)Math.Floor(sale.TotalAmount * pointsPerUnit);
            if (earnedPoints > 0)
            {
                _context.CustomerLoyaltyPointsEntries.Add(new CustomerLoyaltyPointsEntry(
                    order.CustomerId, earnedPoints, LoyaltyPointsReason.EarnedFromOrder, order.Id, _dateTimeProvider.UtcNow));
            }

            if (delivery is not null)
            {
                DeliveryCash.LogClosing(_context, delivery, delivery.ClosedByUserId!.Value, delivery.ClosedAtUtc!.Value);
            }

            await _context.SaveChangesAsync(ct);
            return Result.Success();
        }

        var saleResult = await _completeSaleHandler.HandleOrderAsync(completeSaleCommand, couponDiscount, CloseOrderAsync, cancellationToken, goodsAlreadyOut: delivery is not null);
        if (saleResult.IsFailure)
        {
            return saleResult;
        }

        if (saleResult.Value.WasReplay)
        {
            var closed = await _transactionalExecutor.ExecuteAsync<bool>(async ct =>
            {
                var result = await CloseOrderAsync(saleResult.Value, ct);
                return result.IsSuccess ? Result.Success(true) : Result.Failure<bool>(result.Error!);
            }, cancellationToken);
            if (closed.IsFailure)
            {
                // جهاز تاني سبق وسكّره بنفس الفاتورة = النتيجة صحيحة، بس بلا إشعار ونقاط مرة تانية.
                var completed = await _context.Orders.AsNoTracking()
                    .AnyAsync(o => o.Id == order.Id && o.Status == OrderStatus.Completed, cancellationToken);
                return completed ? saleResult : Result.Failure<CompleteSaleResponse>(closed.Error!);
            }
        }

        if (delivery is not null)
        {
            await DeliveryCash.NotifyShortageAsync(_context, _notificationDispatcher, delivery, cancellationToken);
        }

        await _pushNotifier.NotifyOrderStatusChangedAsync(
            order.CustomerId, "تم تسليم طلبك 🎉", "شكرًا لطلبك، بانتظار طلبك القادم.", cancellationToken);

        return saleResult;
    }
}
