using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Sales.Common;
using SupermarketSystem.Domain.Payments;
using SupermarketSystem.Domain.Sales;

namespace SupermarketSystem.Application.Sales.GetSaleInvoiceById;

public sealed record GetSaleInvoiceByIdQuery(Guid SaleInvoiceId);

public sealed record SaleInvoiceItemDetailDto(
    Guid SaleInvoiceItemId,
    Guid ProductId,
    string ProductName,
    decimal Quantity,
    decimal QuantityReturned,
    decimal UnitPriceSnapshot,
    decimal LineTotal,
    // صافي السطر بعد خصم السطر والعرض وحصته من خصم الفاتورة - أساس حساب مبلغ الإرجاع بالشاشات.
    decimal NetLineTotal);

public sealed record SaleInvoiceDetailDto(
    Guid Id,
    string InvoiceNumber,
    int StatusCode,
    string StatusTitle,
    decimal TotalAmount,
    decimal TotalReturnedAmount,
    DateTime CreatedAtUtc,
    IReadOnlyList<SaleInvoiceItemDetailDto> Items,
    IReadOnlyList<RefundableMethodDto> RefundableByMethod,
    // المرتجع بينقّص الدين أول - شاشات الإرجاع بترجّع للزبون بس اللي زاد عنه.
    decimal RemainingDebt,
    // الدفعات السارية (بلا المعكوسة) - شاشة تغيير طريقة الدفع بالكاشير.
    IReadOnlyList<SaleInvoicePaymentDto>? Payments = null);

public sealed record SaleInvoicePaymentDto(Guid Id, Guid PaymentMethodId, string PaymentMethodName, decimal Amount, string? ExternalReference);

/// <summary>أقصى مبلغ بيترجّع بكل طريقة دفع - شاشات الإرجاع بتوزّع المبلغ عليها لو الفاتورة مدفوعة بأكتر من طريقة.</summary>
public sealed record RefundableMethodDto(Guid PaymentMethodId, string PaymentMethodName, decimal Amount);

/// <summary>
/// أساس شاشة الإرجاع بالكامل — Quantity minus QuantityReturned هي
/// "الكمية القابلة للإرجاع" لكل سطر (الحارس الذري الحقيقي بالباك إند
/// بـProcessReturnHandler، هذا بس عرض للمستخدم قبل ما يقرر شو يرجّع).
/// </summary>
public sealed class GetSaleInvoiceByIdHandler
{
    private readonly IApplicationDbContext _context;

    public GetSaleInvoiceByIdHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<Result<SaleInvoiceDetailDto>> HandleAsync(GetSaleInvoiceByIdQuery query, CancellationToken cancellationToken)
    {
        var invoice = await _context.SaleInvoices.AsNoTracking()
            .Include(s => s.Items)
            .Include(s => s.Payments)
            .FirstOrDefaultAsync(s => s.Id == query.SaleInvoiceId, cancellationToken);

        if (invoice is null)
        {
            return Result.Failure<SaleInvoiceDetailDto>(
                Error.NotFound("Sale.NotFound", $"الفاتورة '{query.SaleInvoiceId}' غير موجودة."));
        }

        var productIds = invoice.Items.Select(i => i.ProductId).Distinct().ToList();
        var productNames = await _context.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken);

        var netTotals = invoice.NetLineTotals();
        var items = invoice.Items
            .Select(i => new SaleInvoiceItemDetailDto(
                i.Id, i.ProductId, productNames.GetValueOrDefault(i.ProductId, "(غير معروف)"),
                i.Quantity, i.QuantityReturned, i.UnitPriceSnapshot, i.LineTotal, netTotals[i.Id]))
            .ToList();

        var refundable = await SaleRefundability.LoadAsync(_context, invoice, cancellationToken);
        var payments = invoice.Payments.Where(p => p.Status == PaymentStatus.Completed).OrderBy(p => p.CreatedAtUtc).ToList();
        var methodIds = refundable.Keys.Concat(payments.Select(p => p.PaymentMethodId)).Distinct().ToList();
        var methodNames = await _context.PaymentMethods.AsNoTracking()
            .Where(m => methodIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);

        var dto = new SaleInvoiceDetailDto(
            invoice.Id, invoice.InvoiceNumber, (int)invoice.Status, StatusTitle(invoice.Status),
            invoice.TotalAmount, invoice.TotalReturnedAmount, invoice.CreatedAtUtc, items,
            refundable.OrderByDescending(r => r.Value)
                .Select(r => new RefundableMethodDto(r.Key, methodNames.GetValueOrDefault(r.Key, "—"), r.Value)).ToList(),
            invoice.RemainingDebt,
            payments.Select(p => new SaleInvoicePaymentDto(p.Id, p.PaymentMethodId, methodNames.GetValueOrDefault(p.PaymentMethodId, "—"), p.Amount, p.ExternalReference)).ToList());

        return Result.Success(dto);
    }

    private static string StatusTitle(SaleInvoiceStatus status) => status switch
    {
        SaleInvoiceStatus.Completed => "مكتملة",
        SaleInvoiceStatus.Voided => "ملغاة",
        SaleInvoiceStatus.PartiallyReturned => "إرجاع جزئي",
        SaleInvoiceStatus.FullyReturned => "إرجاع كامل",
        _ => status.ToString()
    };
}
