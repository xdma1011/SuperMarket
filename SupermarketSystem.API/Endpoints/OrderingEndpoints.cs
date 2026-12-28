using System.Security.Claims;
using SupermarketSystem.API.Common;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Pagination;
using SupermarketSystem.Application.Ordering.AcceptOrder;
using SupermarketSystem.Application.Ordering.AssignOrderDriver;
using SupermarketSystem.Application.Ordering.CompleteOrder;
using SupermarketSystem.Application.Ordering.GetCustomerOrders;
using SupermarketSystem.Application.Ordering.GetDrivers;
using SupermarketSystem.Application.Ordering.GetOrderById;
using SupermarketSystem.Application.Ordering.GetPendingOrders;
using SupermarketSystem.Application.Ordering.PlaceOrder;
using SupermarketSystem.Application.Ordering.RateOrder;
using SupermarketSystem.Application.Ordering.RejectOrder;
using SupermarketSystem.Application.Ordering.Deliveries;
using SupermarketSystem.Domain.Ordering;

namespace SupermarketSystem.API.Endpoints;

/// <summary>
/// أساس تطبيق الزبائن (نقاش صاحب المشروع - راجع دورة حياة Order.cs).
///
/// endpoints الزبون محمية بتوكن الـOTP (RequireCustomer): الزبون بيطلب باسمه هو وبيشوف طلباته هو بس.
///
/// شاشات الكاشير (قبول/رفض/إكمال) محمية بصلاحية Sales.Create الموجودة
/// أصلًا - القبول والإكمال بالنهاية عملية بيع حقيقية.
/// </summary>
public static class OrderingEndpoints
{
    public static IEndpointRouteBuilder MapOrderingEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/orders", async (
            PlaceOrderRequest request,
            ClaimsPrincipal user,
            PlaceOrderHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(new PlaceOrderCommand(
                user.CustomerId(), request.CustomerName, request.BranchId, request.DeliveryNote,
                request.DeliveryLatitude, request.DeliveryLongitude, request.Items, request.CouponCode, request.ClientRequestId), cancellationToken);
            return result.ToHttpResult(response => Results.Created($"/api/v1/orders/{response.OrderId}", response));
        })
        .WithName("PlaceOrder")
        .WithTags("Ordering")
        .RequireCustomer()
        .RequireRateLimiting(RateLimitingExtensions.Orders)
        .WithSummary("(توكن زبون) يقدّم طلب زبون جديد (Pending)، بلا أي تأثير على المخزون لحد ما يُقبل ويُكمَّل.")
        .Produces<PlaceOrderResponse>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest);

        app.MapGet("/api/v1/orders/customers/{customerId:guid}", async (
            Guid customerId, int? pageNumber, int? pageSize,
            GetCustomerOrdersHandler handler,
            CancellationToken cancellationToken) =>
        {
            var paging = PagingBinder.Build(pageNumber, pageSize, search: null, sortBy: null, sortDirection: null);
            var result = await handler.HandleAsync(new GetCustomerOrdersQuery(customerId, paging), cancellationToken);
            return Results.Ok(result);
        })
        .WithName("GetCustomerOrders")
        .WithTags("Ordering")
        .RequireCustomer()
        .WithSummary("(توكن زبون) سجل طلبات زبون واحد.")
        .Produces<PagedResult<OrderListItemDto>>(StatusCodes.Status200OK);

        app.MapPost("/api/v1/orders/{orderId:guid}/rate", async (
            Guid orderId,
            RateOrderRequest request,
            ClaimsPrincipal user,
            RateOrderHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(new RateOrderCommand(user.CustomerId(), orderId, request.Rating, request.Comment), cancellationToken);
            return result.ToHttpResult();
        })
        .WithName("RateOrder")
        .WithTags("Ordering")
        .RequireCustomer()
        .WithSummary("(توكن زبون) يسجّل تقييم (1-5) لطلب مكتمل، مرة واحدة بس.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapGet("/api/v1/orders/{orderId:guid}/customer-view", async (
            Guid orderId,
            ClaimsPrincipal user,
            GetOrderByIdHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(new GetOrderByIdQuery(orderId, ForCustomerId: user.CustomerId()), cancellationToken);
            return result.ToHttpResult();
        })
        .WithName("GetOrderByIdForCustomer")
        .WithTags("Ordering")
        .RequireCustomer()
        .WithSummary("(توكن زبون) تفاصيل طلب واحد لتطبيق الزبائن.")
        .Produces<OrderDetailDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound);

        var cashierGroup = app.MapGroup("/api/v1/orders").WithTags("Ordering").RequirePermission(PermissionCodes.SalesCreate);

        cashierGroup.MapGet("/", async (
            int? pageNumber, int? pageSize, Guid? branchId, int? status,
            GetPendingOrdersHandler handler,
            CancellationToken cancellationToken) =>
        {
            var paging = PagingBinder.Build(pageNumber, pageSize, search: null, sortBy: null, sortDirection: null);
            var statusFilter = status is { } s ? (OrderStatus)s : (OrderStatus?)null;
            var result = await handler.HandleAsync(new GetPendingOrdersQuery(paging, branchId, statusFilter), cancellationToken);
            return Results.Ok(result);
        })
        .WithName("GetPendingOrders")
        .WithSummary("قائمة الطلبات (بانتظار القبول أو مقبولة قيد التجهيز افتراضيًا).")
        .Produces<PagedResult<OrderListItemDto>>(StatusCodes.Status200OK);

        cashierGroup.MapGet("/{orderId:guid}", async (
            Guid orderId,
            GetOrderByIdHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(new GetOrderByIdQuery(orderId), cancellationToken);
            return result.ToHttpResult();
        })
        .WithName("GetOrderById")
        .WithSummary("تفاصيل طلب واحد كاملة، بكل أسطره.")
        .Produces<OrderDetailDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound);

        cashierGroup.MapPost("/{orderId:guid}/accept", async (
            Guid orderId,
            AcceptOrderHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(new AcceptOrderCommand(orderId), cancellationToken);
            return result.ToHttpResult();
        })
        .WithName("AcceptOrder")
        .WithSummary("يقبل الطلب (بانتظار التجهيز) - بلا خصم مخزون أو فاتورة بعد.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        cashierGroup.MapPost("/{orderId:guid}/reject", async (
            Guid orderId,
            RejectOrderRequest request,
            RejectOrderHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(new RejectOrderCommand(orderId, request.Reason), cancellationToken);
            return result.ToHttpResult();
        })
        .WithName("RejectOrder")
        .WithSummary("يرفض الطلب - سبب إلزامي دائمًا.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        cashierGroup.MapPost("/{orderId:guid}/complete", async (
            Guid orderId,
            CompleteOrderRequest request,
            CompleteOrderHandler handler,
            CancellationToken cancellationToken) =>
        {
            var command = new CompleteOrderCommand(orderId, request.Payments, request.ClientRequestId, request.ReceivedCash);
            var result = await handler.HandleAsync(command, cancellationToken);
            return result.ToHttpResult(response => Results.Created($"/api/v1/sales/{response.SaleInvoiceId}", response));
        })
        .WithName("CompleteOrder")
        .WithSummary("لحظة التسليم الفعلية - يحوّل الطلب المقبول لفاتورة بيع حقيقية (تخصم المخزون فعليًا).")
        .Produces(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        cashierGroup.MapPost("/{orderId:guid}/assign-driver", async (
            Guid orderId,
            AssignOrderDriverRequest request,
            AssignOrderDriverHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(new AssignOrderDriverCommand(orderId, request.DriverId), cancellationToken);
            return result.ToHttpResult();
        })
        .WithName("AssignOrderDriver")
        .WithSummary("يسند سائقًا لطلب مقبول (Accepted) - راجع تعليق Order.AssignDriver.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        cashierGroup.MapPost("/{orderId:guid}/dispatch", async (
            Guid orderId,
            DispatchOrderRequest request,
            DispatchOrderHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(
                new DispatchOrderCommand(orderId, request.DriverId, request.DriverName, request.ChangeFloat, request.ClientRequestId), cancellationToken);
            return result.ToHttpResult();
        })
        .WithName("DispatchOrder")
        .WithSummary("طلع مع السائق: الفكة بتطلع من الصندوق، والطلب بيضل مفتوح لحد ما يرجع.")
        .Produces<OrderDeliveryDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        cashierGroup.MapPost("/{orderId:guid}/return-delivery", async (
            Guid orderId,
            ReturnDeliveryRequest request,
            ReturnDeliveryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(new ReturnDeliveryCommand(orderId, request.ReceivedCash), cancellationToken);
            return result.ToHttpResult();
        })
        .WithName("ReturnDelivery")
        .WithSummary("السائق رجع بلا تسليم: الفكة بترجع للصندوق، والطلب بيضل مقبول.")
        .Produces<ReturnDeliveryResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        cashierGroup.MapGet("/driver-shortages", async (
            Guid? branchId,
            GetDriverShortagesHandler handler,
            CancellationToken cancellationToken) => Results.Ok(await handler.HandleAsync(branchId, cancellationToken)))
        .WithName("GetDriverShortages")
        .WithSummary("السائقين اللي سلّموا ناقص ولسا ما سدّوا.")
        .Produces<IReadOnlyList<DriverShortageDto>>(StatusCodes.Status200OK);

        cashierGroup.MapPost("/driver-shortages/{deliveryId:guid}/repay", async (
            Guid deliveryId,
            RepayDriverShortageRequest request,
            RepayDriverShortageHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(new RepayDriverShortageCommand(deliveryId, request.Amount, request.Remaining), cancellationToken);
            return result.ToHttpResult();
        })
        .WithName("RepayDriverShortage")
        .WithSummary("السائق سدّ نقص عليه: الكاش بيدخل الصندوق.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        cashierGroup.MapGet("/drivers", async (
            GetDriversHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(cancellationToken);
            return Results.Ok(result);
        })
        .WithName("GetDrivers")
        .WithSummary("قائمة السائقين الفعّالين - تعبّي قائمة اختيار السائق لحظة إسناد طلب.")
        .Produces<IReadOnlyList<DriverDto>>(StatusCodes.Status200OK);

        return app;
    }

    public sealed record PlaceOrderRequest(
        string? CustomerName, Guid BranchId, string? DeliveryNote, decimal? DeliveryLatitude, decimal? DeliveryLongitude,
        IReadOnlyList<PlaceOrderItemDto> Items, string? CouponCode = null, Guid? ClientRequestId = null);

    public sealed record RejectOrderRequest(string Reason);

    public sealed record CompleteOrderRequest(
        IReadOnlyList<Application.Ordering.CompleteOrder.CompleteOrderPaymentDto> Payments, Guid ClientRequestId, decimal? ReceivedCash = null);

    public sealed record DispatchOrderRequest(Guid? DriverId, string? DriverName, decimal ChangeFloat, Guid ClientRequestId);

    public sealed record ReturnDeliveryRequest(decimal ReceivedCash);

    public sealed record RepayDriverShortageRequest(decimal Amount, decimal Remaining);

    public sealed record RateOrderRequest(int Rating, string? Comment);

    public sealed record AssignOrderDriverRequest(Guid DriverId);
}
