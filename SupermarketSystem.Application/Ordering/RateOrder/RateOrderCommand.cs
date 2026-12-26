using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;

namespace SupermarketSystem.Application.Ordering.RateOrder;

/// <summary>CustomerId = صاحب التوكن؛ طلب زبون تاني = "غير موجود". مؤشر رضا سريع بس، لا يؤثر على أي عملية أخرى.</summary>
public sealed record RateOrderCommand(Guid CustomerId, Guid OrderId, int Rating, string? Comment);

public sealed class RateOrderHandler
{
    private readonly IApplicationDbContext _context;

    public RateOrderHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<Result> HandleAsync(RateOrderCommand command, CancellationToken cancellationToken)
    {
        // IgnoreQueryFilters: الزبون بلا claim فرع فمرشِّح الفرع بيحجب كل شي - والملكية مفحوصة بالشرط نفسه.
        var order = await _context.Orders.IgnoreQueryFilters()
            .FirstOrDefaultAsync(o => o.Id == command.OrderId && o.CustomerId == command.CustomerId, cancellationToken);
        if (order is null)
        {
            return Result.Failure(Error.NotFound("Order.NotFound", $"الطلب '{command.OrderId}' غير موجود."));
        }

        try
        {
            order.Rate(command.Rating, command.Comment?.Trim());
        }
        catch (Domain.Common.DomainException ex)
        {
            return Result.Failure(Error.Validation("Order.InvalidRating", ex.Message));
        }

        await _context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
