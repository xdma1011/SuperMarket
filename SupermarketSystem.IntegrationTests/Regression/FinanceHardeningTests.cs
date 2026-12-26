using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SupermarketSystem.Application.CashManagement.CompleteCashClosing;
using SupermarketSystem.Application.CashManagement.VarianceNotes;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Application.Common.Results;
using SupermarketSystem.Application.Finance.CreateCapitalTransaction;
using SupermarketSystem.Application.Finance.CreateExpense;
using SupermarketSystem.Application.Inventory.RecordComplimentaryIssue;
using SupermarketSystem.Application.Inventory.RecordWasteIssue;
using SupermarketSystem.Application.Partners;
using SupermarketSystem.Application.Purchasing.CompletePurchaseInvoice;
using SupermarketSystem.Application.Purchasing.RecordPurchaseInvoicePayment;
using SupermarketSystem.Domain.CashManagement;
using SupermarketSystem.Domain.Finance;
using SupermarketSystem.Domain.Inventory;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Domain.Partners;
using SupermarketSystem.Infrastructure.Persistence;
using SupermarketSystem.IntegrationTests.Common;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Regression;

/// <summary>أغلاط انلقت بالتجربة العنيفة للعمليات المالية (شركاء، ضيافة، تلف، مصاريف، رأس مال) - 23/12/2026.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class FinanceHardeningTests : IntegrationTestBase
{
    public FinanceHardeningTests(DatabaseFixture fixture) : base(fixture) { }

    private async Task<IServiceScope> AdminScopeAsync()
    {
        var scope = CreateScope();
        await TestDataBuilder.ActAsAdminAsync(scope, Fixture);
        return scope;
    }

    private static T Get<T>(IServiceScope scope) where T : notnull => scope.ServiceProvider.GetRequiredService<T>();

    /// <summary>نفس العملية من كذا طلب سوا، كل واحد بـscope لحاله (زي السيرفر).</summary>
    private async Task<Result<T>[]> TogetherAsync<T>(int count, Func<IServiceScope, Task<Result<T>>> action)
    {
        using var warmUp = await AdminScopeAsync(); // تجهيز المستخدم والفرع مرة وحدة قبل السباق.
        return await Task.WhenAll(Enumerable.Range(0, count).Select(async _ =>
        {
            using var own = await AdminScopeAsync();
            return await action(own);
        }));
    }

    private async Task<Guid> PartnerAsync(AppDbContext db, PartnerType type = PartnerType.Capital)
    {
        var partner = new Partner(Fixture.TestBranchId, $"شريك {Guid.NewGuid():N}", type, null, type == PartnerType.Speculative ? 10m : null, null);
        db.Partners.Add(partner);
        await db.SaveChangesAsync();
        return partner.Id;
    }

    private async Task<(Guid ProductId, Guid UnitId)> ProductAsync(AppDbContext db, decimal stock)
    {
        var (product, unit) = await TestDataBuilder.CreateActiveProductAsync(db, $"صنف {Guid.NewGuid():N}");
        await TestDataBuilder.CreateProductBranchAsync(db, product.Id, Fixture.TestBranchId, 1m);
        await TestDataBuilder.SetStockAsync(db, product.Id, Fixture.TestBranchId, stock);
        await db.Products.Where(p => p.Id == product.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsComplimentaryAllowed, true));
        return (product.Id, unit.Id);
    }

    private static Task<decimal> OnHandAsync(AppDbContext db, Guid productId) =>
        db.Stocks.AsNoTracking().Where(s => s.ProductId == productId).SumAsync(s => s.QuantityOnHand);

    [Fact]
    public async Task استرجاعات_متزامنة_لمستحق_صاحب_المحل_ما_بتطلّع_أكتر_من_المستحق()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var partnerId = await PartnerAsync(db);
        var ownerId = Get<ICurrentUserContext>(scope).UserId!.Value;
        var pocket = await Get<RecordPartnerWithdrawalHandler>(scope).HandleAsync(new RecordPartnerWithdrawalCommand(
            partnerId, 60m, PartnerWithdrawalSource.OwnerPocket, null, null, Guid.NewGuid()), CancellationToken.None);
        Assert.True(pocket.IsSuccess, pocket.Error?.Message);

        var results = await TogetherAsync(6, own => Get<RecordOwnerRepaymentHandler>(own).HandleAsync(new RecordOwnerRepaymentCommand(
            Fixture.TestBranchId, ownerId, 40m, OwnerRepaymentSource.Drawer, null, Guid.NewGuid()), CancellationToken.None));

        Assert.Equal(1, results.Count(r => r.IsSuccess));
        Assert.All(results.Where(r => r.IsFailure), r => Assert.Equal("OwnerRepayment.ExceedsBalance", r.Error!.Code));
        Assert.Equal(20m, results.Single(r => r.IsSuccess).Value);
    }

    [Fact]
    public async Task إضافة_مضاربين_بنفس_اللحظة_ما_بتتجاوز_مجموع_100_بالمية()
    {
        var results = await TogetherAsync(5, own => Get<CreatePartnerHandler>(own).HandleAsync(new CreatePartnerCommand(
            Fixture.TestBranchId, $"مضارب {Guid.NewGuid():N}", PartnerType.Speculative, null, 40m, null), CancellationToken.None));

        Assert.Equal(2, results.Count(r => r.IsSuccess));
        Assert.All(results.Where(r => r.IsFailure), r => Assert.Equal("Partner.SpeculativeTotalExceeded", r.Error!.Code));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ضيافة_أو_تلف_بنفس_اللحظة_ما_بيتهرّبوا_من_علامة_الحد_اليومي(bool complimentary)
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 100m);

        // الحد الافتراضي 10: 3+3+3 تحته، والتلاتة الباقيين فوقه - وكلهم بينقبلوا (§1.6).
        var flagged = complimentary
            ? (await TogetherAsync(6, own => Get<RecordComplimentaryIssueHandler>(own).HandleAsync(
                new RecordComplimentaryIssueCommand(productId, unitId, Fixture.TestBranchId, 3m, null), CancellationToken.None))).Select(r => r.Value.FlaggedForReview)
            : (await TogetherAsync(6, own => Get<RecordWasteIssueHandler>(own).HandleAsync(
                new RecordWasteIssueCommand(productId, unitId, Fixture.TestBranchId, 3m, WasteReason.Expired, null), CancellationToken.None))).Select(r => r.Value.FlaggedForReview);

        Assert.Equal(3, flagged.Count(f => f));
        Assert.Equal(82m, await OnHandAsync(db, productId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task نفس_الضيافة_أو_التلف_انبعتت_كذا_مرة_بتنخصم_مرة_وحدة(bool complimentary)
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 100m);
        var key = Guid.NewGuid();

        var ids = complimentary
            ? (await TogetherAsync(5, own => Get<RecordComplimentaryIssueHandler>(own).HandleAsync(
                new RecordComplimentaryIssueCommand(productId, unitId, Fixture.TestBranchId, 2m, null, ClientRequestId: key), CancellationToken.None))).Select(r => r.Value.StockMovementId)
            : (await TogetherAsync(5, own => Get<RecordWasteIssueHandler>(own).HandleAsync(
                new RecordWasteIssueCommand(productId, unitId, Fixture.TestBranchId, 2m, WasteReason.Expired, null, ClientRequestId: key), CancellationToken.None))).Select(r => r.Value.StockMovementId);

        Assert.Single(ids.Distinct());
        Assert.Equal(98m, await OnHandAsync(db, productId));
    }

    [Fact]
    public async Task نفس_المصروف_أو_حركة_رأس_المال_انبعتت_مرتين_بتتسجّل_مرة_وحدة()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var now = DateTime.UtcNow;
        var expense = new CreateExpenseCommand(Fixture.TestBranchId, ExpenseCategory.Water, 7.5m, now, now.Year, now.Month, null,
            PaidFromDrawer: true, ClientRequestId: Guid.NewGuid());
        var capital = new CreateCapitalTransactionCommand(Fixture.TestBranchId, CapitalTransactionType.Deposit, 11.5m, now, null, ClientRequestId: Guid.NewGuid());

        for (var i = 0; i < 2; i++)
        {
            using var own = await AdminScopeAsync();
            Assert.Equal(expense.ClientRequestId, (await Get<CreateExpenseHandler>(own).HandleAsync(expense, CancellationToken.None)).Value.ExpenseId);
            Assert.Equal(capital.ClientRequestId, (await Get<CreateCapitalTransactionHandler>(own).HandleAsync(capital, CancellationToken.None)).Value.CapitalTransactionId);
        }

        Assert.Equal(1, await db.Expenses.CountAsync());
        Assert.Equal(1, await db.CapitalTransactions.CountAsync());
        Assert.Equal(1, await db.CashDrawerLogs.CountAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task نفس_فاتورة_الشراء_أو_الرصيد_الافتتاحي_انبعتت_كذا_مرة_بتدخل_مرة_وحدة(bool opening)
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 5m);
        var supplier = await TestDataBuilder.CreateSupplierAsync(db);
        var items = new[] { new CompletePurchaseInvoiceItemDto(productId, unitId, 10m, 0.5m, null, null, null) };
        var key = Guid.NewGuid();

        async Task<Guid> SendAsync()
        {
            using var own = await AdminScopeAsync();
            var handler = Get<CompletePurchaseInvoiceHandler>(own);
            var result = opening
                ? await handler.HandleOpeningBalanceAsync(new RecordOpeningBalanceCommand(Fixture.TestBranchId, items, null, key), CancellationToken.None)
                : await handler.HandleAsync(new CompletePurchaseInvoiceCommand(Fixture.TestBranchId, supplier.Id, null, items, ClientRequestId: key), CancellationToken.None);
            Assert.True(result.IsSuccess, result.Error?.Message);
            return result.Value.PurchaseInvoiceId;
        }

        Assert.Equal(await SendAsync(), await SendAsync());
        Assert.Equal(1, await db.PurchaseInvoices.CountAsync());
        Assert.Equal(15m, await OnHandAsync(db, productId));
    }

    [Fact]
    public async Task تفسيرات_فرق_التقفيل_بنفس_اللحظة_ما_بتتجاوز_الفرق()
    {
        using var scope = await AdminScopeAsync();
        var closing = await Get<CompleteCashClosingHandler>(scope).HandleAsync(new CompleteCashClosingCommand(
            Fixture.TestBranchId, DateOnly.FromDateTime(DateTime.UtcNow), 10m, Array.Empty<CompleteCashClosingCountDto>()), CancellationToken.None);
        Assert.True(closing.IsSuccess, closing.Error?.Message);

        var results = await TogetherAsync(6, own => Get<RecordVarianceNoteHandler>(own).HandleAsync(new RecordVarianceNoteCommand(
            closing.Value.CashClosingId, VarianceExplanationReason.Other, 4m, "وهمي", null), CancellationToken.None));

        Assert.Equal(2, results.Count(r => r.IsSuccess));
        Assert.All(results.Where(r => r.IsFailure), r => Assert.Equal("VarianceNote.ExceedsVariance", r.Error!.Code));
    }

    [Fact]
    public async Task فاتورة_شركة_بكسور_أصغر_من_فلس_بتتسكّر_كاملة_بالمبلغ_المعروض_وما_بتقبل_أكتر()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var (productId, unitId) = await ProductAsync(db, 5m);
        var supplier = await TestDataBuilder.CreateSupplierAsync(db);
        var invoice = await Get<CompletePurchaseInvoiceHandler>(scope).HandleAsync(new CompletePurchaseInvoiceCommand(Fixture.TestBranchId, supplier.Id, null,
            new[] { new CompletePurchaseInvoiceItemDto(productId, unitId, 7m, 0.1234m, null, null, null) }), CancellationToken.None);
        Assert.Equal(0.8638m, invoice.Value.TotalAmount);

        async Task<Result<RecordPurchaseInvoicePaymentResponse>> PayAsync(decimal amount)
        {
            using var own = await AdminScopeAsync();
            return await Get<RecordPurchaseInvoicePaymentHandler>(own).HandleAsync(new RecordPurchaseInvoicePaymentCommand(
                invoice.Value.PurchaseInvoiceId, TestDataBuilder.CashPaymentMethodId, amount, null, Guid.NewGuid()), CancellationToken.None);
        }

        Assert.Equal("Payment.AmountMustBePositive", (await PayAsync(0.0004m)).Error?.Code);
        Assert.Equal("Payment.ExceedsInvoiceTotal", (await PayAsync(0.865m)).Error?.Code);
        var paid = await PayAsync(0.864m);
        Assert.True(paid.IsSuccess, paid.Error?.Message);
        Assert.Equal(invoice.Value.TotalAmount, (await db.PurchaseInvoices.AsNoTracking().SingleAsync()).TotalPaidAmount);
        Assert.Equal(0.864m, (await db.CashDrawerLogs.AsNoTracking().SingleAsync()).Amount);
    }

    [Fact]
    public async Task سحب_رأس_مال_أكبر_من_رأس_مال_الشريك_بيمشي_بس_بتنبيه_خطير()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var partnerId = await PartnerAsync(db);
        async Task MoveAsync(CapitalTransactionType type, decimal amount)
        {
            var result = await Get<CreateCapitalTransactionHandler>(scope).HandleAsync(
                new CreateCapitalTransactionCommand(Fixture.TestBranchId, type, amount, DateTime.UtcNow, null, partnerId), CancellationToken.None);
            Assert.True(result.IsSuccess, result.Error?.Message);
        }

        Task<int> AlertsAsync() => db.Notifications.AsNoTracking()
            .Where(n => n.Severity == NotificationSeverity.Critical && n.Title.StartsWith("سحب رأس مال أكبر"))
            .Select(n => n.Title).Distinct().CountAsync(); // نفس التنبيه صف لكل قناة.

        await MoveAsync(CapitalTransactionType.Deposit, 100m);
        await MoveAsync(CapitalTransactionType.Withdrawal, 100m);
        Assert.Equal(0, await AlertsAsync());
        await MoveAsync(CapitalTransactionType.Withdrawal, 0.5m);
        Assert.Equal(1, await AlertsAsync());
    }

    [Fact]
    public async Task مبلغ_بيتقرّب_لصفر_أو_تاريخ_مش_معقول_مرفوض()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var partnerId = await PartnerAsync(db);
        var now = DateTime.UtcNow;

        async Task<string?> CapitalAsync(decimal amount, DateTime at) => (await Get<CreateCapitalTransactionHandler>(scope).HandleAsync(
            new CreateCapitalTransactionCommand(Fixture.TestBranchId, CapitalTransactionType.Deposit, amount, at, null, partnerId), CancellationToken.None)).Error?.Code;
        async Task<string?> WithdrawAsync(decimal amount, DateTime? at) => (await Get<RecordPartnerWithdrawalHandler>(scope).HandleAsync(
            new RecordPartnerWithdrawalCommand(partnerId, amount, PartnerWithdrawalSource.Drawer, null, at, Guid.NewGuid()), CancellationToken.None)).Error?.Code;

        Assert.Equal("CapitalTransaction.AmountInvalid", await CapitalAsync(0.0004m, now));
        Assert.Equal("CapitalTransaction.DateInvalid", await CapitalAsync(1m, new DateTime(9999, 12, 31, 0, 0, 0, DateTimeKind.Utc)));
        Assert.Equal("CapitalTransaction.DateInvalid", await CapitalAsync(1m, new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        Assert.Equal("PartnerWithdrawal.AmountInvalid", await WithdrawAsync(0.0004m, null));
        Assert.Equal("PartnerWithdrawal.DateInvalid", await WithdrawAsync(1m, new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
    }

    /// <summary>سنة غلط بالطباعة (2062) كانت بتخفي المصروف من كل كشوف الربح، وبتسجّل التقفيل بيوم ما حدا بيشوفه.</summary>
    [Fact]
    public async Task سنة_غلط_بالمصروف_أو_التقفيل_أو_الدفعة_مرفوضة_والتاريخ_القريب_مقبول()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var now = DateTime.UtcNow;
        var today = Application.Common.Time.BusinessTime.Default.LocalDate(now);

        async Task<string?> ExpenseAsync(DateTime paid, int year) => (await Get<CreateExpenseHandler>(scope).HandleAsync(
            new CreateExpenseCommand(Fixture.TestBranchId, ExpenseCategory.Rent, 1m, paid, year, 1, null), CancellationToken.None)).Error?.Code;
        Assert.Equal("Expense.DateInvalid", await ExpenseAsync(now, now.Year + 36));
        Assert.Equal("Expense.DateInvalid", await ExpenseAsync(now.AddYears(36), now.Year));
        Assert.Null(await ExpenseAsync(now, now.Year + 1)); // إيجار مدفوع مقدّم.

        async Task<string?> CloseAsync(DateOnly day)
        {
            using var own = await AdminScopeAsync();
            return (await Get<CompleteCashClosingHandler>(own).HandleAsync(new CompleteCashClosingCommand(
                Fixture.TestBranchId, day, 0m, Array.Empty<CompleteCashClosingCountDto>()), CancellationToken.None)).Error?.Code;
        }

        Assert.Equal("CashClosing.BusinessDateInvalid", await CloseAsync(today.AddYears(36)));
        Assert.Equal("CashClosing.BusinessDateInvalid", await CloseAsync(today.AddYears(-1)));
        Assert.Null(await CloseAsync(today.AddDays(-1)));

        var (productId, unitId) = await ProductAsync(db, 1m);
        var supplier = await TestDataBuilder.CreateSupplierAsync(db);
        async Task<string?> BuyAsync(DateOnly? due, DateOnly? expiry) => (await Get<CompletePurchaseInvoiceHandler>(scope).HandleAsync(
            new CompletePurchaseInvoiceCommand(Fixture.TestBranchId, supplier.Id, null,
                new[] { new CompletePurchaseInvoiceItemDto(productId, unitId, 1m, 1m, null, expiry is null ? null : "L1", expiry) }, DueDate: due), CancellationToken.None)).Error?.Code;
        Assert.Equal("PurchaseInvoice.DueDateInvalid", await BuyAsync(DateOnly.MinValue, null));
        Assert.Equal("PurchaseInvoice.BatchExpiryInvalid", await BuyAsync(null, DateOnly.MinValue));
        Assert.Null(await BuyAsync(today.AddDays(30), null));
    }

    [Fact]
    public async Task مبلغ_أكبر_من_سعة_العمود_بيرجع_400_مش_500()
    {
        using var scope = await AdminScopeAsync();
        var db = CreateDbContext(scope);
        var now = DateTime.UtcNow;
        db.ChangeTracker.Clear();
        var error = await Record.ExceptionAsync(() => Get<CreateExpenseHandler>(scope).HandleAsync(
            new CreateExpenseCommand(Fixture.TestBranchId, ExpenseCategory.Water, 1_000_000_000_000_000m, now, now.Year, now.Month, null), CancellationToken.None));
        Assert.NotNull(error);

        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        var middleware = new SupermarketSystem.API.Common.ExceptionHandlingMiddleware(
            _ => Task.FromException(error!), Microsoft.Extensions.Logging.Abstractions.NullLogger<SupermarketSystem.API.Common.ExceptionHandlingMiddleware>.Instance);
        await middleware.InvokeAsync(context);
        Assert.Equal(400, context.Response.StatusCode);
    }
}
