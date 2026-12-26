using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Common.Time;
using SupermarketSystem.Application.Ordering.Coupons;
using SupermarketSystem.Domain.Customers;
using SupermarketSystem.Domain.Ordering;

namespace SupermarketSystem.Application.Ordering.PlaceOrder;

public sealed record PlaceOrderItemDto(Guid ProductId, Guid ProductUnitId, decimal Quantity);

/// <summary>CustomerId = صاحب التوكن (الـendpoint بيحطه، مش جسم الطلب) - رقم الهاتف ما بينقبل من الطلب أبدًا.</summary>
public sealed record PlaceOrderCommand(
    Guid CustomerId,
    string? CustomerName,
    Guid BranchId,
    string? DeliveryNote,
    decimal? DeliveryLatitude,
    decimal? DeliveryLongitude,
    IReadOnlyList<PlaceOrderItemDto> Items,
    string? CouponCode = null,
    // رقم من التطبيق بيضل نفسه لو انعاد إرسال نفس الطلب (انقطاع نت) - بيصير معرّف الطلب، فما بيتكرر.
    Guid? ClientRequestId = null);

/// <summary>EstimatedTotal قبل الكوبون؛ CouponDiscount تقديري (بينحسب فعليًا على أسعار لحظة التسليم).</summary>
public sealed record PlaceOrderResponse(Guid OrderId, decimal EstimatedTotal, string? CouponCode = null, decimal CouponDiscount = 0m);

public static class PlaceOrderValidator
{
    public static Error? Validate(PlaceOrderCommand command)
    {
        if (command.BranchId == Guid.Empty)
        {
            return Error.Validation("Order.BranchRequired", "الفرع مطلوب.");
        }

        if (command.Items.Count == 0)
        {
            return Error.Validation("Order.ItemsRequired", "لازم صنف واحد على الأقل.");
        }

        foreach (var item in command.Items)
        {
            if (item.ProductId == Guid.Empty || item.ProductUnitId == Guid.Empty)
            {
                return Error.Validation("Order.ItemProductRequired", "كل سطر يحتاج منتج ووحدة.");
            }

            if (item.Quantity <= 0)
            {
                return Error.Validation("Order.ItemQuantityInvalid", "الكمية يجب أن تكون موجبة.");
            }
        }

        return null;
    }
}

/// <summary>
/// الزبون معروف ومثبت من توكن الـOTP، ومحظور = مرفوض.
///
/// السعر بكل سطر تقديري فقط (EstimatedUnitPrice = ProductBranch.SellingPrice
/// لحظة الطلب) - نفس مبدأ CompleteSaleCommand: السعر الملزِم الحقيقي
/// يُحسَم لاحقًا لحظة CompleteOrder، لا هون.
/// </summary>
public sealed class PlaceOrderHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ISettingsProvider _settingsProvider;
    private readonly INotificationDispatcher _notificationDispatcher;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ITransactionalExecutor _transactionalExecutor;

    public PlaceOrderHandler(
        IApplicationDbContext context, ISettingsProvider settingsProvider,
        INotificationDispatcher notificationDispatcher, IDateTimeProvider dateTimeProvider,
        ITransactionalExecutor transactionalExecutor)
    {
        _transactionalExecutor = transactionalExecutor;
        _context = context;
        _settingsProvider = settingsProvider;
        _notificationDispatcher = notificationDispatcher;
        _dateTimeProvider = dateTimeProvider;
    }

    public async Task<Result<PlaceOrderResponse>> HandleAsync(PlaceOrderCommand command, CancellationToken cancellationToken)
    {
        var validationError = PlaceOrderValidator.Validate(command);
        if (validationError is not null)
        {
            return Result.Failure<PlaceOrderResponse>(validationError);
        }

        var orderingEnabled = await _settingsProvider.GetBoolAsync(OrderingPolicyKeys.Enabled, defaultValue: true, cancellationToken);
        if (!orderingEnabled)
        {
            return Result.Failure<PlaceOrderResponse>(
                Error.BusinessRule("Order.OrderingDisabled", "استقبال الطلبات متوقّف مؤقتًا - جرّب لاحقًا."));
        }

        var branchExists = await _context.Branches.AsNoTracking().AnyAsync(b => b.Id == command.BranchId, cancellationToken);
        if (!branchExists)
        {
            return Result.Failure<PlaceOrderResponse>(Error.NotFound("Order.BranchNotFound", $"الفرع '{command.BranchId}' غير موجود."));
        }

        var customer = await _context.Customers
            .FirstOrDefaultAsync(c => c.Id == command.CustomerId && !c.IsDeleted, cancellationToken);
        if (customer is null)
        {
            return Result.Failure<PlaceOrderResponse>(Error.NotFound("Order.CustomerNotFound", "حسابك مش موجود - سجّل دخول من جديد."));
        }

        if (customer.IsBlocked)
        {
            return Result.Failure<PlaceOrderResponse>(
                Error.Forbidden("Order.CustomerBlocked", "لا يمكن تقديم طلب - هذا الرقم محظور."));
        }

        if (command.ClientRequestId is { } requestId && requestId != Guid.Empty)
        {
            var existing = await _context.Orders.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(o => o.Id == requestId && o.CustomerId == customer.Id, cancellationToken);
            if (existing)
            {
                var amount = (await OrderAmounts.LoadAsync(_context, new[] { requestId }, _dateTimeProvider.UtcNow, cancellationToken))[requestId];
                var code = await (
                        from r in _context.CouponRedemptions.AsNoTracking()
                        join c in _context.Coupons.AsNoTracking() on r.CouponId equals c.Id
                        where r.OrderId == requestId
                        select c.Code)
                    .FirstOrDefaultAsync(cancellationToken);
                return Result.Success(new PlaceOrderResponse(requestId, amount.Total, code, amount.CouponDiscount));
            }
        }

        customer.NameFromApp(command.CustomerName);

        // IgnoreQueryFilters إلزامي هون: الزبون مش موظف
        // (بلا claim فرع)، فمرشِّح الفروع العام (AppDbContext.SetBranchFilter)
        // بيقرأ BranchId من claim JWT غير موجود أصلًا لطلب زبون، فيحجب كل
        // صف ProductBranch دائمًا - كان يخلي أي طلب حقيقي يفشل بـ
        // Order.ProductNotAvailable مهما كان المنتج متوفرًا فعليًا. آمن
        // هون لأن command.BranchId صريح بالـWhere أصلًا - نفس نمط
        // GetPublicCatalogQuery.
        var productBranches = await _context.ProductBranches.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(pb => pb.BranchId == command.BranchId && command.Items.Select(i => i.ProductId).Contains(pb.ProductId))
            .Select(pb => new { pb.ProductId, pb.SellingPrice, pb.IsAvailableForSale })
            .ToDictionaryAsync(pb => pb.ProductId, cancellationToken);

        var unitIds = command.Items.Select(i => i.ProductUnitId).Distinct().ToList();
        var validUnitIds = await _context.ProductUnits.AsNoTracking()
            .Where(u => unitIds.Contains(u.Id))
            .Select(u => new { u.Id, u.ProductId, u.ConversionFactorToBase })
            .ToListAsync(cancellationToken);

        var order = new Order(customer.Id, command.BranchId, command.DeliveryNote, command.DeliveryLatitude, command.DeliveryLongitude, command.ClientRequestId);

        foreach (var itemDto in command.Items)
        {
            if (!productBranches.TryGetValue(itemDto.ProductId, out var productBranch) || !productBranch.IsAvailableForSale)
            {
                return Result.Failure<PlaceOrderResponse>(Error.Validation(
                    "Order.ProductNotAvailable", $"المنتج '{itemDto.ProductId}' غير متوفر بهذا الفرع."));
            }

            var unit = validUnitIds.FirstOrDefault(u => u.Id == itemDto.ProductUnitId && u.ProductId == itemDto.ProductId);
            if (unit is null)
            {
                return Result.Failure<PlaceOrderResponse>(Error.Validation(
                    "Order.UnitProductMismatch", $"الوحدة '{itemDto.ProductUnitId}' لا تخص المنتج '{itemDto.ProductId}'."));
            }

            // سعر البيع للوحدة الأساسية (نفس CompleteSale): كرتونة 12 حبة = 12 ضعف، مش سعر حبة.
            var unitPrice = productBranch.SellingPrice * unit.ConversionFactorToBase;
            order.AddItem(itemDto.ProductId, itemDto.ProductUnitId, itemDto.Quantity, unitPrice);
        }

        // بعد عروض الكمية - نفس اللي رح تطلع فيه الفاتورة (الحد الأدنى والكوبون بينحسبوا عليه).
        var estimatedTotal = (await OrderAmounts.TotalsAsync(
            _context,
            order.Items.Select(i => new OrderAmountLine(order.Id, order.BranchId, i.ProductId, i.ProductUnitId, i.Quantity, i.EstimatedUnitPrice)).ToList(),
            _dateTimeProvider.UtcNow, cancellationToken))[order.Id];

        var minimumOrderAmount = await _settingsProvider.GetDecimalAsync(OrderingPolicyKeys.MinimumOrderAmount, defaultValue: 0m, cancellationToken);
        if (minimumOrderAmount > 0 && estimatedTotal < minimumOrderAmount)
        {
            return Result.Failure<PlaceOrderResponse>(Error.Validation(
                "Order.BelowMinimumAmount", $"أقل مبلغ مسموح للطلب {minimumOrderAmount:0.000} - إجمالي طلبك الحالي {estimatedTotal:0.000}."));
        }

        _context.Orders.Add(order);

        // كوبون خصم (29/9/2026): بينحجز مع الطلب (بيرجع لو الطلب انرفض). كود غلط = الطلب ما بينقبل برسالة واضحة -
        // الزبون بيصلّح الكود أو بيشيله (أحسن من طلب بيوصل بسعر غير اللي توقّعه).
        CouponRedemption? couponRedemption = null;
        string? couponCode = null;
        var saved = await _transactionalExecutor.ExecuteAsync<bool>(async ct =>
        {
            if (!string.IsNullOrWhiteSpace(command.CouponCode))
            {
                // قفل صف الكوبون لآخر المعاملة (تحديث بلا تغيير): العدّ والحجز لازم يصيروا سوا، وإلا طلبين بنفس اللحظة بيتجاوزوا الحد.
                var normalizedCode = Coupon.NormalizeCode(command.CouponCode);
                await _context.Coupons.Where(c => c.Code == normalizedCode)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsActive, c => c.IsActive), ct);

                var couponCheck = await CouponRules.ValidateForOrderAsync(
                    _context, command.CouponCode, customer.Id, estimatedTotal, _dateTimeProvider.UtcNow, ct);
                if (couponCheck.IsFailure)
                {
                    return Result.Failure<bool>(couponCheck.Error!);
                }

                var (coupon, estimatedDiscount) = couponCheck.Value;
                couponRedemption = new CouponRedemption(coupon.Id, customer.Id, order.Id, estimatedDiscount, _dateTimeProvider.UtcNow);
                couponCode = coupon.Code;
                _context.CouponRedemptions.Add(couponRedemption);
            }

            await _context.SaveChangesAsync(ct);
            return Result.Success(true);
        }, cancellationToken);
        if (saved.IsFailure)
        {
            return Result.Failure<PlaceOrderResponse>(saved.Error!);
        }

        // مؤشر إساءة استخدام محتملة - تنبيه لصاحب المشروع بس، ما بيمنع
        // الطلب إطلاقًا (نفس فلسفة النظام "سماح مع مراجعة").
        var alertThreshold = await _settingsProvider.GetDecimalAsync(OrderingPolicyKeys.DailyOrderCountAlertThreshold, defaultValue: 5m, cancellationToken);
        if (alertThreshold > 0)
        {
            var businessTime = await BusinessTime.LoadAsync(_context, cancellationToken);
            var (todayStartUtc, todayEndUtc) = businessTime.DayRangeUtc(businessTime.LocalDate(_dateTimeProvider.UtcNow));
            var todaysOrderCount = await _context.Orders.AsNoTracking()
                .CountAsync(o => o.CustomerId == customer.Id && o.CreatedAtUtc >= todayStartUtc && o.CreatedAtUtc < todayEndUtc, cancellationToken);

            if (todaysOrderCount >= alertThreshold)
            {
                await _notificationDispatcher.NotifyAsync(
                    "تكرار طلبات مرتفع",
                    $"الزبون '{customer.FullName}' ({customer.Phone}) قدّم {todaysOrderCount} طلب اليوم - راجع نشاطه.",
                    cancellationToken,
                    link: "/orders");
            }
        }

        return Result.Success(new PlaceOrderResponse(order.Id, estimatedTotal, couponCode, couponRedemption?.EstimatedDiscountAmount ?? 0m));
    }
}
