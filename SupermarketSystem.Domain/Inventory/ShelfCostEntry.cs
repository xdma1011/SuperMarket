using SupermarketSystem.Domain.Common;

namespace SupermarketSystem.Domain.Inventory;

/// <summary>
/// متوسط تكلفة الحبة الموجودة عالرف لصنف (بلا دفعات) بفرع، من لحظة EffectiveAtUtc لحد السطر اللي بعده (23/12/2026، قرار صاحب المشروع).
/// سطر جديد كل ما تدخل بضاعة بتكلفتها (شراء، نقل، إرجاع، إلغاء بيعة). الصنف اللي بيخلص عن الرف بياخد سعر الشراء الجديد لحاله.
/// </summary>
public class ShelfCostEntry : Entity, IBranchOwned
{
    public Guid ProductId { get; private set; }
    public Guid BranchId { get; private set; }
    public DateTime EffectiveAtUtc { get; private set; }
    public decimal AverageUnitCost { get; private set; }

    private ShelfCostEntry() { } // EF Core

    public ShelfCostEntry(Guid productId, Guid branchId, DateTime effectiveAtUtc, decimal averageUnitCost)
    {
        if (averageUnitCost < 0)
        {
            throw new DomainException("متوسط التكلفة ما بصير يكون سالب.");
        }

        ProductId = productId;
        BranchId = branchId;
        EffectiveAtUtc = effectiveAtUtc;
        AverageUnitCost = averageUnitCost;
    }

    /// <summary>الموجود عالرف قبل الاستلام بمتوسطه + المستلم بتكلفته. رف فاضي (أو سالب) أو تكلفة سابقة مجهولة = تكلفة المستلم.</summary>
    public static decimal Blend(decimal onHandBefore, decimal? currentAverage, decimal receivedQuantity, decimal receivedUnitCost) =>
        onHandBefore <= 0 || currentAverage is not { } average
            ? Math.Round(receivedUnitCost, 6, MidpointRounding.AwayFromZero)
            : Math.Round((onHandBefore * average + receivedQuantity * receivedUnitCost) / (onHandBefore + receivedQuantity), 6, MidpointRounding.AwayFromZero);
}
