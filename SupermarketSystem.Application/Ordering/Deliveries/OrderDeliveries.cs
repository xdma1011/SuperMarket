using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Common.Policies;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Domain.CashManagement;
using SupermarketSystem.Domain.Common;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Domain.Ordering;

namespace SupermarketSystem.Application.Ordering.Deliveries;

/// <summary>طلعة السائق المفتوحة، زي ما بتبين على الطلب بشاشات الموظفين.</summary>
public sealed record OrderDeliveryDto(
    Guid Id, Guid OrderId, string DriverName, decimal ChangeFloat, decimal AmountDue, DateTime DispatchedAtUtc, DateTime? ReportedAtUtc, Guid? ReportedPaymentMethodId)
{
    public static OrderDeliveryDto From(OrderDelivery d) =>
        new(d.Id, d.OrderId, d.DriverName, d.ChangeFloat, d.AmountDue, d.DispatchedAtUtc, d.ReportedAtUtc, d.ReportedPaymentMethodId);
}

public sealed record DriverShortageDto(Guid DeliveryId, string DriverName, string CustomerName, DateTime ClosedAtUtc, decimal Shortage, decimal Remaining);

/// <summary>نقاط مشتركة بين إنهاء الطلعة بتسليم وإنهائها برجوع.</summary>
internal static class DeliveryCash
{
    public static Task<OrderDelivery?> OpenAsync(IApplicationDbContext context, Guid orderId, CancellationToken cancellationToken) =>
        context.OrderDeliveries.FirstOrDefaultAsync(d => d.OrderId == orderId && d.Status == OrderDeliveryStatus.Out, cancellationToken);

    public static void Log(IApplicationDbContext context, OrderDelivery delivery, CashDrawerMovementType type, decimal amount, Guid userId, DateTime now)
    {
        if (amount > 0)
        {
            context.CashDrawerLogs.Add(new CashDrawerLog(delivery.BranchId, type, amount, CashDrawerReferenceType.OrderDelivery, delivery.Id, userId, now));
        }
    }

    /// <summary>الفكة رجعت كاملة، والناقص طلع معه: مجموعهم = اللي انحط بالصندوق فعلًا، فالتقفيل بيطلع مطابق والنقص بيضل على السائق.</summary>
    public static void LogClosing(IApplicationDbContext context, OrderDelivery delivery, Guid userId, DateTime now)
    {
        Log(context, delivery, CashDrawerMovementType.PayIn, delivery.ChangeFloat, userId, now);
        Log(context, delivery, CashDrawerMovementType.PayOut, delivery.Shortage, userId, now);
    }

    public static async Task NotifyShortageAsync(
        IApplicationDbContext context, INotificationDispatcher dispatcher, OrderDelivery delivery, CancellationToken cancellationToken)
    {
        if (delivery.Shortage <= 0)
        {
            return;
        }

        await dispatcher.NotifyAsync(
            $"سائق سلّم ناقص — {delivery.DriverName} {delivery.Shortage:0.000} د.أ",
            $"الفرع: {await AlertText.BranchNameAsync(context, delivery.BranchId, cancellationToken)}\n" +
            $"استلم منه: {await AlertText.UserNameAsync(context, delivery.ClosedByUserId, cancellationToken)}\n" +
            $"المطلوب: {delivery.ExpectedCash:0.000} (منها فكة {delivery.ChangeFloat:0.000})\nسلّم: {delivery.ReceivedCash:0.000}\n" +
            "انكتب عليه، وبينسدّ من شاشة طلبات الزباين بالكاشير. اسأل السائق نفسه كمان.",
            cancellationToken, NotificationSeverity.Critical, link: "/orders");
    }
}

public sealed record DispatchOrderCommand(Guid OrderId, Guid? DriverId, string? DriverName, decimal ChangeFloat, Guid ClientRequestId);

/// <summary>"طلع مع السائق": الفكة بتطلع من الصندوق والمبلغ بيتثبّت. السائق من الموظفين (DriverId) أو من برّا (اسمه بس).</summary>
public sealed class DispatchOrderHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly ITransactionalExecutor _transaction;
    private readonly ICatalogVersionService _catalogVersion;

    public DispatchOrderHandler(
        IApplicationDbContext context, ICurrentUserContext currentUser, IDateTimeProvider clock, ITransactionalExecutor transaction, ICatalogVersionService catalogVersion)
    {
        _context = context;
        _currentUser = currentUser;
        _clock = clock;
        _transaction = transaction;
        _catalogVersion = catalogVersion;
    }

    public async Task<Result<OrderDeliveryDto>> HandleAsync(DispatchOrderCommand command, CancellationToken cancellationToken)
    {
        if (command.ClientRequestId == Guid.Empty)
        {
            return Result.Failure<OrderDeliveryDto>(Error.Validation("Delivery.ClientRequestIdRequired", "رقم الطلب ناقص. حدّث الصفحة وجرّب مرة تانية."));
        }

        var changeFloat = MoneyInputPolicy.Round(command.ChangeFloat);
        var name = command.DriverName?.Trim();
        if (changeFloat is < 0 or > OrderDelivery.MaxChangeFloat || name is { Length: > OrderDelivery.MaxDriverNameLength })
        {
            return Result.Failure<OrderDeliveryDto>(Error.Validation(
                "Delivery.Invalid", $"الفكة لازم تكون بين 0 و{OrderDelivery.MaxChangeFloat:0}، واسم السائق لحد {OrderDelivery.MaxDriverNameLength} حرف."));
        }

        if (command.DriverId is { } driverId)
        {
            name = await _context.Users.AsNoTracking()
                .Where(u => u.Id == driverId && u.IsActive && !u.IsDeleted).Select(u => u.FullName).FirstOrDefaultAsync(cancellationToken);
            if (name is null)
            {
                return Result.Failure<OrderDeliveryDto>(Error.NotFound("Driver.NotFound", "السائق غير موجود أو غير فعّال."));
            }

            name = name.Length > OrderDelivery.MaxDriverNameLength ? name[..OrderDelivery.MaxDriverNameLength] : name;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return Result.Failure<OrderDeliveryDto>(Error.Validation("Delivery.DriverRequired", "اختار السائق أو اكتب اسمه."));
        }

        var userId = _currentUser.UserId ?? throw new InvalidOperationException("لا يمكن إخراج طلب بلا هوية مستخدم مصادَق عليها.");
        return await _transaction.ExecuteAsync<OrderDeliveryDto>(async ct =>
        {
            // قفل الطلب لآخر المعاملة: طلعتين، أو طلعة ورفض، بنفس اللحظة.
            var claimed = await _context.Orders
                .Where(o => o.Id == command.OrderId && o.Status == OrderStatus.Accepted)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Accepted), ct);
            var replay = await _context.OrderDeliveries.AsNoTracking().FirstOrDefaultAsync(d => d.ClientRequestId == command.ClientRequestId, ct);
            if (replay is not null)
            {
                return replay.OrderId == command.OrderId
                    ? Result.Success(OrderDeliveryDto.From(replay))
                    : Result.Failure<OrderDeliveryDto>(Error.Conflict("Delivery.DuplicateRequest", "رقم الطلب مستعمل. حدّث الصفحة وجرّب."));
            }

            if (claimed == 0)
            {
                return await _context.Orders.AsNoTracking().AnyAsync(o => o.Id == command.OrderId, ct)
                    ? Result.Failure<OrderDeliveryDto>(Error.Conflict("Order.InvalidTransition", "السائق بياخد الطلب المقبول بس. حدّث الصفحة."))
                    : Result.Failure<OrderDeliveryDto>(Error.NotFound("Order.NotFound", "الطلب غير موجود."));
            }

            if (await DeliveryCash.OpenAsync(_context, command.OrderId, ct) is { } open)
            {
                return Result.Failure<OrderDeliveryDto>(Error.Conflict("Delivery.AlreadyOut", $"الطلب أصلًا مع {open.DriverName}. سجّل رجوعه أول."));
            }

            var now = _clock.UtcNow;
            // النسخة قبل الأسعار: سعر تغيّر بينهم بيطلع كفرق بالتسليم (مرفوض بوضوح)، مش بيع بسعر غلط بصمت.
            var version = await _catalogVersion.GetCurrentVersionAsync(ct);
            var order = await _context.Orders.AsNoTracking().Where(o => o.Id == command.OrderId)
                .Select(o => new { o.BranchId, Products = o.Items.Select(i => i.ProductId).ToList() }).FirstAsync(ct);
            var amount = (await OrderAmounts.LoadAsync(_context, new[] { command.OrderId }, now, ct))[command.OrderId];
            var promotions = await OrderAmounts.ActivePromotionsAsync(_context, order.Products, new[] { order.BranchId }, now, ct);
            var applied = promotions.ToDictionary(p => p.Key.ProductId, p => p.Value.PromotionId);

            var delivery = new OrderDelivery(
                command.OrderId, order.BranchId, command.DriverId, name, changeFloat, amount.Total, amount.CouponDiscount, version,
                applied.Count == 0 ? null : JsonSerializer.Serialize(applied), userId, now, command.ClientRequestId);
            _context.OrderDeliveries.Add(delivery);
            DeliveryCash.Log(_context, delivery, CashDrawerMovementType.PayOut, changeFloat, userId, now);
            await _context.SaveChangesAsync(ct);
            await _context.Orders.Where(o => o.Id == command.OrderId).ExecuteUpdateAsync(
                s => s.SetProperty(o => o.DriverId, command.DriverId).SetProperty(o => o.DriverAssignedAtUtc, now), ct);
            return Result.Success(OrderDeliveryDto.From(delivery));
        }, cancellationToken);
    }
}

public sealed record ReturnDeliveryCommand(Guid OrderId, decimal ReceivedCash);
public sealed record ReturnDeliveryResponse(decimal Shortage, bool WasReplay);

/// <summary>رجع بلا تسليم: الفكة بترجع للصندوق، والطلب بيضل مقبول (بيطلع مرة تانية أو بيتلغى).</summary>
public sealed class ReturnDeliveryHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly ITransactionalExecutor _transaction;
    private readonly INotificationDispatcher _dispatcher;

    public ReturnDeliveryHandler(
        IApplicationDbContext context, ICurrentUserContext currentUser, IDateTimeProvider clock, ITransactionalExecutor transaction, INotificationDispatcher dispatcher)
    {
        _context = context;
        _currentUser = currentUser;
        _clock = clock;
        _transaction = transaction;
        _dispatcher = dispatcher;
    }

    public async Task<Result<ReturnDeliveryResponse>> HandleAsync(ReturnDeliveryCommand command, CancellationToken cancellationToken)
    {
        var userId = _currentUser.UserId ?? throw new InvalidOperationException("لا يمكن تسجيل رجوع سائق بلا هوية مستخدم مصادَق عليها.");
        var saved = await _transaction.ExecuteAsync<(OrderDelivery Delivery, bool WasReplay)>(async ct =>
        {
            await _context.Orders.Where(o => o.Id == command.OrderId && o.Status == OrderStatus.Accepted)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Accepted), ct);
            var delivery = await DeliveryCash.OpenAsync(_context, command.OrderId, ct);
            if (delivery is null)
            {
                // الرد ضاع وكبس مرة تانية.
                var last = await _context.OrderDeliveries.AsNoTracking().Where(d => d.OrderId == command.OrderId)
                    .OrderByDescending(d => d.DispatchedAtUtc).FirstOrDefaultAsync(ct);
                return last is { Status: OrderDeliveryStatus.Returned }
                    ? Result.Success((last, true))
                    : Result.Failure<(OrderDelivery, bool)>(Error.NotFound("Delivery.NotOut", "الطلب مش مع سائق. حدّث الصفحة."));
            }

            try
            {
                delivery.Return(userId, _clock.UtcNow, MoneyInputPolicy.Round(command.ReceivedCash));
            }
            catch (DomainException ex)
            {
                return Result.Failure<(OrderDelivery, bool)>(Error.Validation("Delivery.ReceivedInvalid", ex.Message));
            }

            DeliveryCash.LogClosing(_context, delivery, userId, delivery.ClosedAtUtc!.Value);
            await _context.SaveChangesAsync(ct);
            await _context.Orders.Where(o => o.Id == command.OrderId).ExecuteUpdateAsync(
                s => s.SetProperty(o => o.DriverId, (Guid?)null).SetProperty(o => o.DriverAssignedAtUtc, (DateTime?)null), ct);
            return Result.Success((delivery, false));
        }, cancellationToken);
        if (saved.IsFailure)
        {
            return Result.Failure<ReturnDeliveryResponse>(saved.Error!);
        }

        if (!saved.Value.WasReplay)
        {
            await DeliveryCash.NotifyShortageAsync(_context, _dispatcher, saved.Value.Delivery, cancellationToken);
        }

        return Result.Success(new ReturnDeliveryResponse(saved.Value.Delivery.Shortage, saved.Value.WasReplay));
    }
}

public sealed class GetDriverShortagesHandler
{
    private readonly IApplicationDbContext _context;
    public GetDriverShortagesHandler(IApplicationDbContext context) => _context = context;

    public async Task<IReadOnlyList<DriverShortageDto>> HandleAsync(Guid? branchId, CancellationToken cancellationToken) =>
        await _context.OrderDeliveries.AsNoTracking()
            .Where(d => (branchId == null || d.BranchId == branchId) && d.Status != OrderDeliveryStatus.Out && d.ExpectedCash - d.ReceivedCash - d.RepaidAmount > 0)
            .OrderBy(d => d.ClosedAtUtc)
            .Join(_context.Orders, d => d.OrderId, o => o.Id, (d, o) => new { d, o.CustomerId })
            .Join(_context.Customers.IgnoreQueryFilters(), x => x.CustomerId, c => c.Id, (x, c) => new DriverShortageDto(
                x.d.Id, x.d.DriverName, c.FullName, x.d.ClosedAtUtc!.Value, x.d.ExpectedCash - x.d.ReceivedCash, x.d.ExpectedCash - x.d.ReceivedCash - x.d.RepaidAmount))
            .ToListAsync(cancellationToken);
}

/// <summary>Remaining = الباقي اللي كان ظاهر على الشاشة: هو اللي بيمنع تسجيل نفس الدفعة مرتين (رد ضاع، أو جهازين).</summary>
public sealed record RepayDriverShortageCommand(Guid DeliveryId, decimal Amount, decimal Remaining);

public sealed class RepayDriverShortageHandler
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly ITransactionalExecutor _transaction;

    public RepayDriverShortageHandler(IApplicationDbContext context, ICurrentUserContext currentUser, IDateTimeProvider clock, ITransactionalExecutor transaction)
    {
        _context = context;
        _currentUser = currentUser;
        _clock = clock;
        _transaction = transaction;
    }

    public async Task<Result> HandleAsync(RepayDriverShortageCommand command, CancellationToken cancellationToken)
    {
        var amount = MoneyInputPolicy.Round(command.Amount);
        if (amount <= 0 || amount > command.Remaining)
        {
            return Result.Failure(Error.Validation("Delivery.RepayInvalid", "المبلغ لازم يكون أكبر من صفر ومش أكثر من الباقي عليه."));
        }

        var userId = _currentUser.UserId ?? throw new InvalidOperationException("لا يمكن تسجيل سداد بلا هوية مستخدم مصادَق عليها.");
        var saved = await _transaction.ExecuteAsync<bool>(async ct =>
        {
            var delivery = await _context.OrderDeliveries.AsNoTracking().FirstOrDefaultAsync(d => d.Id == command.DeliveryId, ct);
            if (delivery is null)
            {
                return Result.Failure<bool>(Error.NotFound("Delivery.NotFound", "النقص مش موجود."));
            }

            var paid = await _context.OrderDeliveries
                .Where(d => d.Id == command.DeliveryId && d.Status != OrderDeliveryStatus.Out && d.ExpectedCash - d.ReceivedCash - d.RepaidAmount == command.Remaining)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.RepaidAmount, d => d.RepaidAmount + amount), ct);
            if (paid == 0)
            {
                return Result.Failure<bool>(Error.Conflict("Delivery.RepayChanged", "الباقي على السائق تغيّر. حدّث الصفحة وتأكد."));
            }

            DeliveryCash.Log(_context, delivery, CashDrawerMovementType.PayIn, amount, userId, _clock.UtcNow);
            await _context.SaveChangesAsync(ct);
            return Result.Success(true);
        }, cancellationToken);
        return saved.IsSuccess ? Result.Success() : Result.Failure(saved.Error!);
    }
}
