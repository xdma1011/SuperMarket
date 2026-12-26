using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Domain.Payments;
using SupermarketSystem.Domain.Sales;

namespace SupermarketSystem.Application.Sales.Common;

/// <summary>أقصى مبلغ ممكن يترجّع بكل طريقة دفع على فاتورة = المدفوع فيها فعليًا ناقص اللي ترجّع فيها قبل.</summary>
public static class SaleRefundability
{
    public static async Task<Dictionary<Guid, decimal>> LoadAsync(
        IApplicationDbContext context, SaleInvoice invoice, CancellationToken cancellationToken)
    {
        var refunded = await (
                from payment in context.ReturnInvoicePayments.AsNoTracking()
                join returned in context.ReturnInvoices.AsNoTracking() on payment.ReturnInvoiceId equals returned.Id
                where returned.OriginalSaleInvoiceId == invoice.Id
                group payment by payment.PaymentMethodId into g
                select new { MethodId = g.Key, Amount = g.Sum(p => p.Amount) })
            .ToDictionaryAsync(x => x.MethodId, x => x.Amount, cancellationToken);

        return invoice.Payments.Where(p => p.Status == PaymentStatus.Completed)
            .GroupBy(p => p.PaymentMethodId)
            .ToDictionary(g => g.Key, g => Math.Max(0m, g.Sum(p => p.Amount) - refunded.GetValueOrDefault(g.Key)));
    }
}
