using SupermarketSystem.Domain.Common;

namespace SupermarketSystem.Domain.Inventory;

/// <summary>
/// بضاعة انباعت والمخزون سالب (قبل ما توصل فاتورتها) بتتسجّل بآخر تكلفة معروفة، ولما توصل بسعر تاني الفرق لازم يدخل بالربح (قرار صاحب المشروع
/// 26/12/2026). سجل تاريخي بينكتب لحظة الوصول وبينحسب بشهرها - البيعات القديمة وكشوف الشهور اللي نزلت ما بتتغيّر.
/// </summary>
public class NegativeStockCostCorrection : Entity, IBranchOwned
{
    public Guid ProductId { get; private set; }
    public Guid BranchId { get; private set; }
    public Guid? ProductBatchId { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }

    /// <summary>الكمية (بالوحدة الأساسية) اللي طلعت بالتكلفة القديمة.</summary>
    public decimal Quantity { get; private set; }
    public decimal RecordedUnitCost { get; private set; }
    public decimal ActualUnitCost { get; private set; }

    /// <summary>موجب = تكلفة زيادة (بتنقص الربح)، سالب = البضاعة وصلت أرخص.</summary>
    public decimal Amount { get; private set; }

    private NegativeStockCostCorrection() { } // EF Core

    public NegativeStockCostCorrection(
        Guid productId, Guid branchId, Guid? productBatchId, DateTime occurredAtUtc, decimal quantity, decimal recordedUnitCost, decimal actualUnitCost)
    {
        if (quantity <= 0)
        {
            throw new DomainException("كمية تصحيح التكلفة لازم تكون أكبر من صفر.");
        }

        ProductId = productId;
        BranchId = branchId;
        ProductBatchId = productBatchId;
        OccurredAtUtc = occurredAtUtc;
        Quantity = quantity;
        RecordedUnitCost = recordedUnitCost;
        ActualUnitCost = actualUnitCost;
        Amount = Math.Round(quantity * (actualUnitCost - recordedUnitCost), 6, MidpointRounding.AwayFromZero);
    }
}
