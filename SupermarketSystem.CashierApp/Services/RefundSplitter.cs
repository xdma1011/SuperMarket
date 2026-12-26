namespace SupermarketSystem.CashierApp.Services;

/// <summary>
/// فاتورة مدفوعة بأكتر من طريقة (عربون كاش والباقي فيزا): السيرفر ما بيقبل يرجّع بطريقة أكتر من اللي اندفع فيها. الطريقة المختارة أول
/// لحد المدفوع فيها، والباقي على الطرق التانية. لو المدفوع كله ما بيغطي (فاتورة بالدين) بنبعته زي ما هو والسيرفر بيوضّح السبب.
/// </summary>
public static class RefundSplitter
{
    public static List<(Guid MethodId, decimal Amount)> Split(
        decimal total, Guid selectedMethodId, IReadOnlyList<RefundableMethodDto>? refundable)
    {
        // كوبون غطّى الفاتورة كلها: البضاعة بترجع للمخزون بلا أي مبلغ (دفعة بصفر بتنرفض).
        if (total == 0)
        {
            return new List<(Guid, decimal)>();
        }

        if (refundable is null || total > refundable.Sum(r => r.Amount) || refundable.All(r => r.PaymentMethodId != selectedMethodId))
        {
            return new List<(Guid, decimal)> { (selectedMethodId, total) };
        }

        var result = new List<(Guid, decimal)>();
        var left = total;
        foreach (var method in refundable.OrderByDescending(r => r.PaymentMethodId == selectedMethodId))
        {
            var amount = Math.Min(left, method.Amount);
            if (amount > 0)
            {
                result.Add((method.PaymentMethodId, amount));
                left -= amount;
            }
        }

        return result;
    }
}
