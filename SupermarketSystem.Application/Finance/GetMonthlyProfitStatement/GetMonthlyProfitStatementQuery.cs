using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Application.Common.Costing;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Common.Time;
using SupermarketSystem.Domain.Finance;
using SupermarketSystem.Domain.Inventory;
using SupermarketSystem.Domain.Purchasing;
using SupermarketSystem.Domain.Sales;

namespace SupermarketSystem.Application.Finance.GetMonthlyProfitStatement;

public sealed record GetMonthlyProfitStatementQuery(Guid BranchId, int Year, int Month);

public sealed record ExpenseByCategoryDto(ExpenseCategory Category, decimal Amount);

/// <summary>المصاريف حسب النوع اللي بيعرّفه صاحب المحل (29/9/2026). ExpenseTypeId=null = سجل قديم بلا نوع (ما بيصير بعد الـMigration).</summary>
public sealed record ExpenseByTypeDto(Guid? ExpenseTypeId, string TypeName, decimal Amount);

/// <summary>
/// كشف ربح شهري لفرع واحد - مستقل تمامًا عن رأس المال (CapitalTransaction):
/// هذا رقم إعلامي "كيف كان الشهر"، ما يغيّر أي رصيد تلقائيًا (طلب صاحب
/// المشروع صراحة 17/9/2026).
///
/// ═══════════════════════════════════════════════════════════════════
/// تعريف كل رقم (لتفادي أي لبس لاحق):
/// ═══════════════════════════════════════════════════════════════════
/// - TotalSales/TotalReturnedAmount/NetRevenue: بنفس تعريف GetSalesSummaryQuery
///   بالضبط (فواتير غير ملغاة أُنشئت خلال الشهر بهذا الفرع، ناقص كل
///   مرتجعاتها المسجَّلة على الفاتورة الأصلية - بغض النظر متى تم الإرجاع
///   فعليًا، نفس اتفاقية SaleInvoice.TotalReturnedAmount الموجودة أصلًا).
/// - CostOfGoodsSold: (Quantity - QuantityReturned) × UnitCostSnapshot لكل
///   سطر بيع بهالفواتير - يستثني الكمية المرتجعة فعليًا من كل سطر (نفس
///   منطق NetRevenue بالضبط، بس على مستوى السطر لا الفاتورة).
/// - ItemsExcludedNoCostHistory: عدد أسطر البيع بلا UnitCostSnapshot (منتج
///   بيع قبل أي فاتورة شراء مسجَّلة له) - **مُستبعدة كليًا** من
///   CostOfGoodsSold، لا مُحتسبة بتكلفة صفر (كان رح يضخّم GrossProfit
///   بشكل مضلِّل). أي رقم بهالحقل غير صفر = الربح المعروض هون أعلى من
///   الحقيقي فعليًا، ويحتاج مراجعة يدوية لتلك الأسطر تحديدًا.
///   (27/10/2026) صنف بلا تاريخ شراء بيتسعّر بتكلفة تقديرية = سعر البيع × (1 − `Costing.EstimatedMarginPercent`، افتراضي 15%) بدل
///   الاستبعاد، ومعلَّمة (`IsCostEstimated`/`EstimatedCostItemsCount`). هامش 0 = التعطيل والاستبعاد القديم.
/// - GrossProfit = NetRevenue - CostOfGoodsSold.
/// - TotalExpenses: مصاريف Expense بنفس (BranchId، PeriodYear، PeriodMonth)
///   المطلوبة - لا PaymentDateUtc (راجع تعليق Expense.cs بالـDomain).
/// - StocktakeSurplusValue/StocktakeShortageValue: قرار صاحب المشروع
///   الصريح (21/9/2026) - فروقات الجرد (`StockMovement` بنوع
///   `StocktakeCorrectionIncrease`/`StocktakeCorrectionDecrease`) بشهر
///   *اعتماد* الجرد نفسه (لا تاريخ دفع منفصل، الحدث لحظي). التقييم بنفس
///   منطق `UnitCostSnapshot` بالضبط (تكلفة الدفعة المباشرة للمتتبَّع،
///   متوسط مرجّح من فواتير الشراء المستلمة لغير المتتبَّع) - بس بفارق
///   جوهري واحد: هذا رقم **محسوب لحظيًا بكل استدعاء للتقرير، لا Snapshot
///   مجمَّد** (`StockMovement` ما بتحمل تكلفة مخزَّنة وقتها زي
///   `SaleInvoiceItem.UnitCostSnapshot`) - فلو انضافت فاتورة شراء بتاريخ
///   رجعي (Backdated) لنفس الشهر بعد ما اتشاف التقرير، الرقم ممكن يتغيّر
///   بمرّة تانية. المتوسط المرجّح هون محسوب حتى *نهاية* الشهر المطلوب
///   (`periodEndUtc`)، لا لحظة كل حركة بالضبط - تبسيط مقصود لتفادي استعلام
///   منفصل لكل حركة جرد، مقبول لأنه أصلًا رقم غير مجمَّد بطبيعته.
///   `StocktakeMovementsExcludedNoCostHistory`: نفس فلسفة
///   `ItemsExcludedNoCostHistory` بالضبط - حركة جرد لمنتج بلا تاريخ شراء
///   سابق تُستبعَد كليًا، لا تُحتسب بتكلفة صفر.
/// - WasteLossValue: قرار صاحب المشروع (24/9/2026) - التلف/الهلاك
///   (`MovementType.WasteOut`) خسارة بشهر حدوثه، **إلا** لو مستبدَل من
///   الشركة (`IsReplacedBySupplier` - الشركة عوّضت، فما في خسارة على المحل).
///   نفس تقييم فروقات الجرد بالضبط (تكلفة دفعة/متوسط الرف لحظة الحركة،
///   محسوب لحظيًا لا مجمَّد)، و`WasteMovementsExcludedNoCostHistory` نفس
///   فلسفة الاستبعاد (بلا تاريخ شراء = مستبعد، لا تكلفة صفر).
/// - ComplimentaryCostValue: قرار صاحب المشروع (29/9/2026، "اكيد تنحسب وضروري مشان الكشف يكون واضح") -
///   الضيافة/الاستهلاك الداخلي (`MovementType.ComplimentaryOut`) تكلفة بشهر حدوثها، بنفس تقييم التلف بالضبط،
///   و`ComplimentaryMovementsExcludedNoCostHistory` نفس فلسفة الاستبعاد.
/// - NetProfit = GrossProfit - TotalExpenses + StocktakeSurplusValue -
///   StocktakeShortageValue - WasteLossValue - ComplimentaryCostValue - NegativeStockCostCorrection. هذا الرقم النهائي "ربح الشهر".
/// </summary>
public sealed class GetMonthlyProfitStatementHandler
{
    private readonly IApplicationDbContext _context;

    public GetMonthlyProfitStatementHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<Result<GetMonthlyProfitStatementResponse>> HandleAsync(
        GetMonthlyProfitStatementQuery query, CancellationToken cancellationToken)
    {
        if (query.Month is < 1 or > 12)
        {
            return Result.Failure<GetMonthlyProfitStatementResponse>(
                Error.Validation("ProfitStatement.InvalidMonth", "الشهر لازم يكون بين 1 و12."));
        }

        var branchExists = await _context.Branches.AsNoTracking().AnyAsync(b => b.Id == query.BranchId, cancellationToken);
        if (!branchExists)
        {
            return Result.Failure<GetMonthlyProfitStatementResponse>(
                Error.NotFound("ProfitStatement.BranchNotFound", "الفرع مش موجود."));
        }

        // الشهر بتوقيت المحل (29/9/2026) - بيعة الساعة 1 الصبح بأول الشهر (محلي) من الشهر الجديد، مش القديم.
        var businessTime = await BusinessTime.LoadAsync(_context, cancellationToken);
        var (periodStartUtc, periodEndUtc) = businessTime.MonthRangeUtc(query.Year, query.Month);

        var invoices = _context.SaleInvoices.AsNoTracking()
            .Where(s => s.BranchId == query.BranchId && s.Status != SaleInvoiceStatus.Voided
                        && s.CreatedAtUtc >= periodStartUtc && s.CreatedAtUtc < periodEndUtc);

        var salesAggregate = await invoices
            .GroupBy(_ => 1)
            .Select(g => new { TotalSales = g.Sum(s => s.TotalAmount), TotalReturnedAmount = g.Sum(s => s.TotalReturnedAmount) })
            .FirstOrDefaultAsync(cancellationToken);

        var totalSales = salesAggregate?.TotalSales ?? 0m;
        var totalReturnedAmount = salesAggregate?.TotalReturnedAmount ?? 0m;
        var netRevenue = totalSales - totalReturnedAmount;

        var items = _context.SaleInvoiceItems.AsNoTracking()
            .Join(invoices, i => i.SaleInvoiceId, s => s.Id, (i, s) => i);

        var costAggregate = await items
            .Where(i => i.UnitCostSnapshot != null)
            .GroupBy(_ => 1)
            .Select(g => new { CostOfGoodsSold = g.Sum(i => (i.Quantity - i.QuantityReturned) * i.UnitCostSnapshot!.Value) })
            .FirstOrDefaultAsync(cancellationToken);

        var costOfGoodsSold = costAggregate?.CostOfGoodsSold ?? 0m;
        var itemsExcludedNoCostHistory = await items.CountAsync(i => i.UnitCostSnapshot == null, cancellationToken);
        var estimatedSaleItems = await items.CountAsync(i => i.IsCostEstimated, cancellationToken);

        var grossProfit = netRevenue - costOfGoodsSold;

        var expensesByCategory = await _context.Expenses.AsNoTracking()
            .Where(e => e.BranchId == query.BranchId && e.PeriodYear == query.Year && e.PeriodMonth == query.Month)
            .GroupBy(e => e.Category)
            .Select(g => new ExpenseByCategoryDto(g.Key, g.Sum(e => e.Amount)))
            .ToListAsync(cancellationToken);

        var totalExpenses = expensesByCategory.Sum(e => e.Amount);

        var typeTotals = await _context.Expenses.AsNoTracking()
            .Where(e => e.BranchId == query.BranchId && e.PeriodYear == query.Year && e.PeriodMonth == query.Month)
            .GroupBy(e => e.ExpenseTypeId)
            .Select(g => new { TypeId = g.Key, Amount = g.Sum(e => e.Amount) })
            .ToListAsync(cancellationToken);
        var typeIds = typeTotals.Where(t => t.TypeId != null).Select(t => t.TypeId!.Value).ToList();
        var types = await _context.ExpenseTypes.AsNoTracking()
            .Where(t => typeIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => new { t.Name, t.SortOrder }, cancellationToken);
        var expensesByType = typeTotals
            .Select(t => new
            {
                Dto = new ExpenseByTypeDto(t.TypeId,
                    t.TypeId is { } id && types.TryGetValue(id, out var type) ? type.Name : "بلا نوع", t.Amount),
                Sort = t.TypeId is { } sid && types.TryGetValue(sid, out var st) ? st.SortOrder : int.MaxValue
            })
            .OrderBy(x => x.Sort).ThenBy(x => x.Dto.TypeName)
            .Select(x => x.Dto)
            .ToList();

        var estimatedMarginPercent = await EstimatedCost.LoadMarginPercentAsync(_context, cancellationToken);
        var inventory = await GetInventoryVarianceAndWasteAsync(query.BranchId, periodStartUtc, periodEndUtc, estimatedMarginPercent, cancellationToken);

        var negativeStockCostCorrection = await _context.NegativeStockCostCorrections.AsNoTracking()
            .Where(c => c.BranchId == query.BranchId && c.OccurredAtUtc >= periodStartUtc && c.OccurredAtUtc < periodEndUtc)
            .SumAsync(c => (decimal?)c.Amount, cancellationToken) ?? 0m;

        var netProfit = grossProfit - totalExpenses
            + inventory.StocktakeSurplusValue - inventory.StocktakeShortageValue - inventory.WasteLossValue
            - inventory.ComplimentaryCostValue - negativeStockCostCorrection;

        return Result.Success(new GetMonthlyProfitStatementResponse(
            query.BranchId, query.Year, query.Month,
            totalSales, totalReturnedAmount, netRevenue,
            costOfGoodsSold, itemsExcludedNoCostHistory, grossProfit,
            totalExpenses, expensesByCategory,
            inventory.StocktakeSurplusValue, inventory.StocktakeShortageValue, inventory.StocktakeExcludedNoCostHistory,
            inventory.WasteLossValue, inventory.WasteExcludedNoCostHistory,
            netProfit, expensesByType)
        {
            ComplimentaryCostValue = inventory.ComplimentaryCostValue,
            ComplimentaryMovementsExcludedNoCostHistory = inventory.ComplimentaryExcludedNoCostHistory,
            EstimatedCostItemsCount = estimatedSaleItems + inventory.EstimatedMovementsCount,
            NegativeStockCostCorrection = negativeStockCostCorrection
        });
    }

    private sealed record InventoryValuation(
        decimal StocktakeSurplusValue, decimal StocktakeShortageValue, int StocktakeExcludedNoCostHistory,
        decimal WasteLossValue, int WasteExcludedNoCostHistory,
        decimal ComplimentaryCostValue, int ComplimentaryExcludedNoCostHistory, int EstimatedMovementsCount = 0);

    private async Task<InventoryValuation> GetInventoryVarianceAndWasteAsync(
        Guid branchId, DateTime periodStartUtc, DateTime periodEndUtc, decimal estimatedMarginPercent, CancellationToken cancellationToken)
    {
        var movements = await _context.StockMovements.AsNoTracking()
            .Where(m => m.BranchId == branchId
                        && (m.MovementType == MovementType.StocktakeCorrectionIncrease
                            || m.MovementType == MovementType.StocktakeCorrectionDecrease
                            || (m.MovementType == MovementType.WasteOut && !m.IsReplacedBySupplier)
                            || m.MovementType == MovementType.ComplimentaryOut)
                        && m.OccurredAtUtc >= periodStartUtc && m.OccurredAtUtc < periodEndUtc)
            .Select(m => new { m.MovementType, m.ProductId, m.ProductBatchId, m.QuantityBase, m.OccurredAtUtc })
            .ToListAsync(cancellationToken);

        if (movements.Count == 0)
        {
            return new InventoryValuation(0m, 0m, 0, 0m, 0, 0m, 0);
        }

        // تكلفة الحبة (دفعة أو متوسط الرف لحظة الحركة) - نفس مصدر ملخّص الضيافة الشهري.
        var costs = await MovementUnitCosts.LoadWithEstimatesAsync(
            _context, movements.Select(m => (m.ProductId, m.ProductBatchId, m.OccurredAtUtc)).ToList(), periodEndUtc, cancellationToken,
            branchId, estimatedMarginPercent);
        var unitCostOf = costs.UnitCostOf;
        var estimatedMovements = 0;

        var surplusValue = 0m;
        var shortageValue = 0m;
        var stocktakeExcludedCount = 0;
        var wasteLossValue = 0m;
        var wasteExcludedCount = 0;
        var complimentaryValue = 0m;
        var complimentaryExcludedCount = 0;

        foreach (var movement in movements)
        {
            var unitCost = unitCostOf(movement.ProductId, movement.ProductBatchId, movement.OccurredAtUtc);

            var isWaste = movement.MovementType == MovementType.WasteOut;
            var isComplimentary = movement.MovementType == MovementType.ComplimentaryOut;

            if (unitCost is null)
            {
                if (isWaste)
                {
                    wasteExcludedCount++;
                }
                else if (isComplimentary)
                {
                    complimentaryExcludedCount++;
                }
                else
                {
                    stocktakeExcludedCount++;
                }
                continue;
            }

            if (costs.IsEstimated(movement.ProductId, movement.ProductBatchId))
            {
                estimatedMovements++;
            }

            var value = movement.QuantityBase * unitCost.Value;
            if (isWaste)
            {
                wasteLossValue += value;
            }
            else if (isComplimentary)
            {
                complimentaryValue += value;
            }
            else if (movement.MovementType == MovementType.StocktakeCorrectionIncrease)
            {
                surplusValue += value;
            }
            else
            {
                shortageValue += value;
            }
        }

        return new InventoryValuation(surplusValue, shortageValue, stocktakeExcludedCount, wasteLossValue, wasteExcludedCount,
            complimentaryValue, complimentaryExcludedCount, estimatedMovements);
    }
}

public sealed record GetMonthlyProfitStatementResponse(
    Guid BranchId,
    int Year,
    int Month,
    decimal TotalSales,
    decimal TotalReturnedAmount,
    decimal NetRevenue,
    decimal CostOfGoodsSold,
    int ItemsExcludedNoCostHistory,
    decimal GrossProfit,
    decimal TotalExpenses,
    IReadOnlyList<ExpenseByCategoryDto> ExpensesByCategory,
    decimal StocktakeSurplusValue,
    decimal StocktakeShortageValue,
    int StocktakeMovementsExcludedNoCostHistory,
    decimal WasteLossValue,
    int WasteMovementsExcludedNoCostHistory,
    decimal NetProfit,
    IReadOnlyList<ExpenseByTypeDto> ExpensesByType)
{
    /// <summary>تكلفة الضيافة/الاستهلاك الداخلي بالشهر (29/9/2026) - بتنطرح من صافي الربح.</summary>
    public decimal ComplimentaryCostValue { get; init; }
    public int ComplimentaryMovementsExcludedNoCostHistory { get; init; }

    /// <summary>
    /// فرق تكلفة بضاعة انباعت بالسالب ووصلت هالشهر بسعر غير اللي تسجّلت فيه (26/12/2026). موجب = بينطرح من صافي الربح، سالب = بينضاف.
    /// </summary>
    public decimal NegativeStockCostCorrection { get; init; }

    /// <summary>
    /// أسطر بيع + حركات (جرد/تلف/ضيافة) انحسبت بتكلفة تقديرية من سعر البيع (27/10/2026) لأن الصنف بلا تاريخ شراء. داخلة بالأرقام فوق
    /// (بعكس "المستبعدة") بس الربح تقدير مش حقيقة - بتنعدّ بتحذير الكشف مع المستبعدة.
    /// </summary>
    public int EstimatedCostItemsCount { get; init; }
}
