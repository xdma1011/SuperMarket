using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.CashierSync.ReportHeldCart;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Sales.ChangePaymentMethod;
using SupermarketSystem.Domain.Audit;
using SupermarketSystem.Domain.CashManagement;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Domain.Ordering;
using SupermarketSystem.Domain.Payments;
using SupermarketSystem.Domain.Sales;

namespace SupermarketSystem.Application.CashManagement.CompleteCashClosing;

/// <summary>
/// رقابة الوردية (27/12/2026): الحركات اللي الكاشير بيقدر يخبّي وراها مصاري وما بتبين بفرق الصندوق ولا إلها تنبيه لحالها -
/// كاش انسجّل فيزا، دين على زبون دفع، خصم، فتح درج، دفعة مورد، بيعة باسم زميل، فاتورة معلّقة انحذفت، تغيير طريقة دفع. ملخّص واحد مع كل تقفيل بدل تنبيه لكل حركة.
/// تعليم مش منع (§1.6). null = ما في إشي يستاهل.
/// </summary>
internal static class ShiftWatchSummary
{
    private const int MaxLinesPerSection = 8;

    public static async Task<(string Message, NotificationSeverity Severity)?> BuildAsync(
        IApplicationDbContext context, Guid branchId, DateTime? afterUtc, DateTime untilUtc, decimal countedCash, CancellationToken cancellationToken)
    {
        // بوقت الوصول (زي التقفيل نفسه): بيعة أوفلاين بتنحسب بالوردية اللي انحسبت مصاريها فيها.
        var invoices = context.SaleInvoices.AsNoTracking()
            .Where(s => s.BranchId == branchId && s.Status != SaleInvoiceStatus.Voided
                        && (s.ReceivedAtUtc ?? s.CreatedAtUtc) <= untilUtc
                        && (afterUtc == null || (s.ReceivedAtUtc ?? s.CreatedAtUtc) > afterUtc));

        var debts = await invoices
            .Where(s => s.CustomerId != null && !s.IsAtCostWithdrawal
                        && s.TotalAmount - s.TotalReturnedAmount - s.TotalPaidAmount + s.TotalRefundedAmount > 0)
            .OrderByDescending(s => s.TotalAmount)
            .Select(s => new
            {
                s.InvoiceNumber, s.CustomerNameSnapshot, s.CustomerId, s.CreatedByUserId,
                Debt = s.TotalAmount - s.TotalReturnedAmount - s.TotalPaidAmount + s.TotalRefundedAmount
            })
            .ToListAsync(cancellationToken);

        // خصم الكوبون بينخزّن بنفس الخانة، ومش خصم من الموظف (نفس قاعدة تقرير الخصومات).
        var invoiceDiscounts = await invoices
            .Where(s => s.DiscountId == null && s.DiscountAmountSnapshot > 0 && !context.CouponRedemptions.Any(r => r.SaleInvoiceId == s.Id))
            .Select(s => new { s.CreatedByUserId, Amount = s.DiscountAmountSnapshot })
            .ToListAsync(cancellationToken);
        var lineDiscounts = await context.SaleInvoiceItems.AsNoTracking()
            .Where(i => i.DiscountId == null && i.DiscountSnapshot > 0)
            .Join(invoices, i => i.SaleInvoiceId, s => s.Id, (i, s) => new { s.CreatedByUserId, Amount = i.DiscountSnapshot })
            .ToListAsync(cancellationToken);

        var cards = await context.SaleInvoicePayments.AsNoTracking()
            .Where(p => p.BranchId == branchId && p.Status == PaymentStatus.Completed && p.CreatedAtUtc <= untilUtc && (afterUtc == null || p.CreatedAtUtc > afterUtc))
            .Join(context.PaymentMethods.Where(m => !m.AffectsCashDrawer), p => p.PaymentMethodId, m => m.Id, (p, m) => new { UserId = (Guid?)p.UserId, m.Name, p.Amount })
            .ToListAsync(cancellationToken);

        var drawerOpens = await context.DrawerOpenEvents.AsNoTracking()
            .Where(o => o.BranchId == branchId && (o.RecordedAtUtc ?? o.OccurredAtUtc) <= untilUtc && (afterUtc == null || (o.RecordedAtUtc ?? o.OccurredAtUtc) > afterUtc))
            .Select(o => new { UserId = (Guid?)o.UserId, o.Reason })
            .ToListAsync(cancellationToken);

        var supplierCash = await context.CashDrawerLogs.AsNoTracking()
            .Where(c => c.BranchId == branchId && c.ReferenceType == CashDrawerReferenceType.PurchaseInvoiceDraft
                        && c.MovementType == CashDrawerMovementType.PurchasePaymentCashOut
                        && c.OccurredAtUtc <= untilUtc && (afterUtc == null || c.OccurredAtUtc > afterUtc))
            .Select(c => new { UserId = (Guid?)c.UserId, c.Amount })
            .ToListAsync(cancellationToken);

        // البيعة مكتوبة باسم اللي باعها (SoldByUserId من الكاشير)؛ مين بعتها فعلًا بسجل التدقيق بس.
        var otherNames = await invoices
            .Join(context.AuditLogs.Where(a => a.EntityType == nameof(SaleInvoice) && a.Action == AuditAction.Created && a.UserId != null),
                s => s.Id, a => a.EntityId, (s, a) => new { Seller = s.CreatedByUserId, Sender = a.UserId, s.TotalAmount })
            .Where(x => x.Seller != null && x.Seller != x.Sender)
            .ToListAsync(cancellationToken);

        var methodChanges = await context.SaleInvoicePayments.AsNoTracking()
            .Where(p => p.BranchId == branchId && p.Status == PaymentStatus.Reversed && p.ReversedReason!.StartsWith(ChangePaymentMethodHandler.ReasonPrefix)
                        && p.ReversedAtUtc <= untilUtc && (afterUtc == null || p.ReversedAtUtc > afterUtc))
            .OrderBy(p => p.ReversedAtUtc)
            .Join(context.SaleInvoices, p => p.SaleInvoiceId, s => s.Id, (p, s) => new { p.ReversedByUserId, p.Amount, p.ReversedReason, s.InvoiceNumber })
            .ToListAsync(cancellationToken);

        var heldCarts = (await context.AuditLogs.AsNoTracking()
                .Where(a => a.BranchId == branchId && a.EntityType == ReportHeldCartHandler.AuditEntityType
                            && a.OccurredAtUtc <= untilUtc && (afterUtc == null || a.OccurredAtUtc > afterUtc))
                .OrderBy(a => a.OccurredAtUtc)
                .Select(a => new { a.UserId, a.NewValues })
                .ToListAsync(cancellationToken))
            .Select(a => (Cart: JsonSerializer.Deserialize<ReportHeldCartCommand>(a.NewValues!)!, a.UserId))
            // التقفيل انعاد (إعادة عدّ): نفس المعلّقة بتوصل مرتين، بتهمنا آخر حالة.
            .GroupBy(c => c.Cart.CartId).Select(g => g.Last())
            .Select(c => (c.Cart, UserId: c.Cart.CashierUserId ?? c.UserId)).ToList();

        // الوضع هلق مش بس هالوردية: مصاري برّا المحل لحد ما ترجع.
        var outside = await context.OrderDeliveries.AsNoTracking()
            .Where(d => d.BranchId == branchId && d.Status == OrderDeliveryStatus.Out).OrderBy(d => d.DispatchedAtUtc).ToListAsync(cancellationToken);
        var shortages = await context.OrderDeliveries.AsNoTracking()
            .Where(d => d.BranchId == branchId && d.Status != OrderDeliveryStatus.Out && d.ExpectedCash - d.ReceivedCash - d.RepaidAmount > 0)
            .OrderBy(d => d.ClosedAtUtc).ToListAsync(cancellationToken);

        var userIds = debts.Select(d => d.CreatedByUserId).Concat(invoiceDiscounts.Select(d => d.CreatedByUserId)).Concat(lineDiscounts.Select(d => d.CreatedByUserId))
            .Concat(cards.Select(c => c.UserId)).Concat(drawerOpens.Select(o => o.UserId)).Concat(supplierCash.Select(c => c.UserId))
            .Concat(methodChanges.Select(m => m.ReversedByUserId)).Concat(heldCarts.Select(h => h.UserId))
            .Concat(outside.Select(d => (Guid?)d.DispatchedByUserId)).Concat(shortages.Select(d => d.ClosedByUserId))
            .Concat(otherNames.SelectMany(o => new[] { o.Seller, o.Sender }))
            .OfType<Guid>().Distinct().ToList();
        var names = await context.Users.IgnoreQueryFilters().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
        string Name(Guid? id) => id is { } key && names.TryGetValue(key, out var name) ? name : "غير معروف";
        var customerIds = debts.Select(d => d.CustomerId!.Value).Distinct().ToList();
        var customers = await context.Customers.AsNoTracking().Where(c => customerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.FullName, cancellationToken);

        var lines = new List<string>();
        void Section(string title, IEnumerable<string> rows)
        {
            var all = rows.ToList();
            if (all.Count == 0)
            {
                return;
            }

            lines.Add(title);
            lines.AddRange(all.Take(MaxLinesPerSection).Select(r => $"- {r}"));
            if (all.Count > MaxLinesPerSection)
            {
                lines.Add($"- و{all.Count - MaxLinesPerSection} غيرهم");
            }
        }

        Section("بيع بالدين (اسأل الزبون إذا دفع):", debts.Select(d =>
            $"{(customers.TryGetValue(d.CustomerId!.Value, out var customer) ? customer : d.CustomerNameSnapshot)}: {Money(d.Debt)} - {d.InvoiceNumber}، سجّلها {Name(d.CreatedByUserId)}"));
        Section("دفعات لموردين طلعت من الصندوق (راجع صور الفواتير):", supplierCash.Select(c => $"{Name(c.UserId)}: {Money(c.Amount)}"));
        Section("خصومات يدوية:", invoiceDiscounts.Concat(lineDiscounts).GroupBy(d => d.CreatedByUserId)
            .Select(g => $"{Name(g.Key)}: {g.Count()} خصم بـ{Money(g.Sum(d => d.Amount))}"));
        Section("فتح الصندوق بلا بيع:", drawerOpens.GroupBy(o => o.UserId)
            .Select(g => $"{Name(g.Key)}: {g.Count()} مرة، منها {g.Count(o => string.IsNullOrWhiteSpace(o.Reason))} بلا سبب"));
        Section("بيعات مكتوبة باسم موظف وبعتها غيره (طبيعي لو كانت بالطابور من وردية قبل):", otherNames.GroupBy(o => (o.Seller, o.Sender))
            .Select(g => $"{Name(g.Key.Sender)} بعت {g.Count()} بيعة باسم {Name(g.Key.Seller)} بـ{Money(g.Sum(o => o.TotalAmount))}"));
        string Cart((ReportHeldCartCommand Cart, Guid? UserId) h) =>
            $"{Name(h.UserId)}: {Money(h.Cart.Total)}{(string.IsNullOrWhiteSpace(h.Cart.Note) ? "" : $" ({h.Cart.Note})")} - {h.Cart.Items}";
        Section("فواتير معلّقة انحذفت بلا بيع (الزبون دفع ومشي؟):", heldCarts.Where(h => h.Cart.Outcome == HeldCartOutcome.Discarded).Select(Cart));
        Section("فواتير معلّقة انباعت بأقل من مبلغها:", heldCarts.Where(h => h.Cart.Outcome == HeldCartOutcome.SoldForLess)
            .Select(h => $"{Name(h.UserId)}: كانت {Money(h.Cart.Total)} وانباعت بـ{Money(h.Cart.SoldTotal ?? 0m)} - كان فيها {h.Cart.Items}"));
        Section("فواتير ضلت معلّقة لآخر الوردية:", heldCarts.Where(h => h.Cart.Outcome == HeldCartOutcome.LeftAtClosing).Select(Cart));
        Section("تغيير طريقة الدفع:", methodChanges.Select(m =>
            $"{Name(m.ReversedByUserId)}: {Money(m.Amount)} {m.ReversedReason![ChangePaymentMethodHandler.ReasonPrefix.Length..]} - {m.InvoiceNumber}"));
        Section("طلبات لسا مع السائق وقت التقفيل (الفكة طالعة من الصندوق):", outside.Select(d =>
            $"{d.DriverName}: طلب بـ{Money(d.AmountDue)}، وفكة {Money(d.ChangeFloat)} سجّلها {Name(d.DispatchedByUserId)}"));
        Section("نقص على السائقين ما انسدّ:", shortages.Select(d =>
            $"{d.DriverName}: {Money(d.Shortage - d.RepaidAmount)} - استلم منه {Name(d.ClosedByUserId)}"));
        var suspicious = lines.Count > 0;

        Section("طابقها مع كشف البنك (كاش مسجّل فيزا ما بيبين بالصندوق):", cards.GroupBy(c => (c.UserId, c.Name))
            .OrderBy(g => g.Key.Name).ThenByDescending(g => g.Sum(c => c.Amount))
            .Select(g => $"{g.Key.Name} - {Name(g.Key.UserId)}: {g.Count()} عملية بـ{Money(g.Sum(c => c.Amount))}"));
        if (lines.Count == 0)
        {
            return null;
        }

        lines.Insert(0, $"الكاش اللي لازم يوصلك: {Money(countedCash)} (عدّه بإيدك، هاد الرقم اللي كتبه اللي قفّل).");
        return (string.Join("\n", lines), suspicious ? NotificationSeverity.Warning : NotificationSeverity.Info);
    }

    private static string Money(decimal value) => value.ToString("0.000", CultureInfo.InvariantCulture);
}
