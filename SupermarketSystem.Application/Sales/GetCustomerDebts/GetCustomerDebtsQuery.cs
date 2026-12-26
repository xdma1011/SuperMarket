using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Domain.Sales;

namespace SupermarketSystem.Application.Sales.GetCustomerDebts;

public sealed record CustomerDebtDto(
    Guid CustomerId,
    string CustomerName,
    decimal TotalInvoiced,
    decimal TotalPaid,
    decimal RemainingDebt,
    int UnpaidInvoiceCount);

public sealed record GetCustomerDebtsResponse(
    IReadOnlyList<CustomerDebtDto> Customers, decimal GrandTotalDebt);

/// <summary>
/// نسخة طبق الأصل من GetSupplierDebtsQuery بالاتجاه المعاكس (الزبون
/// يدين لنا، لا نحن للمورد) - "بيع بالدين" (CLAUDE.md، طلب صاحب المشروع
/// الصريح 22/9/2026). بس فواتير بيع Completed/PartiallyReturned/
/// FullyReturned (كل الحالات ما عدا Voided - فاتورة ملغاة ما فيها دين
/// أصلًا) لزبون معروف (CustomerId != null - بيع لزبون walk-in ما بيقدر
/// يكون بالدين أصلًا، راجع CompleteSaleCommand). الدين لكل فاتورة = SaleInvoice.RemainingDebt
/// (صافي بعد المرتجع والمسترجع - الإرجاع بينقّص الدين لحاله، 23/12/2026)، مجمّع على مستوى
/// الزبون بلا Ledger مخزَّن. TotalAmount وTotalPaidAmount صافيين كمان، فالفرق بينهم = الدين.
/// </summary>
public sealed class GetCustomerDebtsHandler
{
    private readonly IApplicationDbContext _context;

    public GetCustomerDebtsHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<GetCustomerDebtsResponse> HandleAsync(CancellationToken cancellationToken)
    {
        var invoices = await _context.SaleInvoices.AsNoTracking()
            .Where(s => s.Status != SaleInvoiceStatus.Voided && s.CustomerId != null)
            .Select(s => new { CustomerId = s.CustomerId!.Value, Total = s.TotalAmount - s.TotalReturnedAmount, Paid = s.TotalPaidAmount - s.TotalRefundedAmount })
            .ToListAsync(cancellationToken);

        var customerNames = await _context.Customers.AsNoTracking()
            .ToDictionaryAsync(c => c.Id, c => c.FullName, cancellationToken);

        var grouped = invoices
            .GroupBy(i => i.CustomerId)
            .Select(g => new CustomerDebtDto(
                g.Key,
                customerNames.GetValueOrDefault(g.Key, "(غير معروف)"),
                g.Sum(i => i.Total),
                g.Sum(i => Math.Min(i.Paid, i.Total)),
                g.Sum(i => Math.Max(0m, i.Total - i.Paid)),
                g.Count(i => i.Total > i.Paid)))
            .Where(c => c.RemainingDebt > 0)
            .OrderByDescending(c => c.RemainingDebt)
            .ToList();

        return new GetCustomerDebtsResponse(grouped, grouped.Sum(c => c.RemainingDebt));
    }
}
