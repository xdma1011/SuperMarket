using Microsoft.EntityFrameworkCore;
using SupermarketSystem.Domain.Audit;
using SupermarketSystem.Domain.Backups;
using SupermarketSystem.Domain.Branches;
using SupermarketSystem.Domain.CashManagement;
using SupermarketSystem.Domain.Catalog;
using SupermarketSystem.Domain.Common;
using SupermarketSystem.Domain.Customers;
using SupermarketSystem.Domain.Finance;
using SupermarketSystem.Domain.Identity;
using SupermarketSystem.Domain.Inventory;
using SupermarketSystem.Domain.Notifications;
using SupermarketSystem.Domain.Ordering;
using SupermarketSystem.Domain.Partners;
using SupermarketSystem.Domain.Employees;
using SupermarketSystem.Domain.Payments;
using SupermarketSystem.Domain.Purchasing;
using SupermarketSystem.Domain.Sales;
using SupermarketSystem.Domain.Settings;

namespace SupermarketSystem.Application.Common.Interfaces;

/// <summary>
/// The persistence contract Application code depends on, implemented by
/// Infrastructure's AppDbContext (dependency inversion — Application never
/// references EF Core's DbContext type directly, only DbSet&lt;T&gt;/
/// SaveChangesAsync, which is why Application references the EF Core
/// abstractions package). This is the deliberate alternative to a generic
/// IRepository&lt;T&gt;: EF Core's DbSet/change-tracking already IS the
/// repository/unit-of-work, per the Architecture Review's explicit
/// instruction not to wrap it in another layer of abstraction.
///
/// No command/query handlers exist yet in Phase C — this interface exists
/// so Infrastructure has something concrete to implement now, ready for
/// Application-layer command/query handlers in a later phase.
/// </summary>
public interface IApplicationDbContext
{
    // Identity
    DbSet<User> Users { get; }
    DbSet<Role> Roles { get; }
    DbSet<Permission> Permissions { get; }
    DbSet<UserRole> UserRoles { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<UserBranch> UserBranches { get; }
    DbSet<UserLoginLog> UserLoginLogs { get; }
    DbSet<UserDevice> UserDevices { get; }
    DbSet<UserSession> UserSessions { get; }
    DbSet<UserPasskey> UserPasskeys { get; }

    // Branches
    DbSet<Branch> Branches { get; }

    // Catalog
    DbSet<Product> Products { get; }
    DbSet<ProductUnit> ProductUnits { get; }
    DbSet<ProductBarcode> ProductBarcodes { get; }
    DbSet<ProductCategory> ProductCategories { get; }
    DbSet<ProductBranch> ProductBranches { get; }
    DbSet<UnitOfMeasure> UnitsOfMeasure { get; }
    DbSet<PriceChangeRequest> PriceChangeRequests { get; }

    // Inventory
    DbSet<ProductBatch> ProductBatches { get; }
    DbSet<StockMovement> StockMovements { get; }
    DbSet<Stock> Stocks { get; }
    DbSet<ShelfCostEntry> ShelfCostEntries { get; }
    DbSet<NegativeStockCostCorrection> NegativeStockCostCorrections { get; }
    DbSet<Stocktake> Stocktakes { get; }
    DbSet<StocktakeItem> StocktakeItems { get; }
    DbSet<StockTransfer> StockTransfers { get; }
    DbSet<StockTransferItem> StockTransferItems { get; }

    // Purchasing
    DbSet<Supplier> Suppliers { get; }
    DbSet<PurchaseInvoice> PurchaseInvoices { get; }
    DbSet<PurchaseInvoicePayment> PurchaseInvoicePayments { get; }
    DbSet<PurchaseInvoiceItem> PurchaseInvoiceItems { get; }
    DbSet<PurchaseInvoiceDraft> PurchaseInvoiceDrafts { get; }

    // Sales
    DbSet<SaleInvoice> SaleInvoices { get; }
    DbSet<SaleInvoiceItem> SaleInvoiceItems { get; }
    DbSet<SaleInvoicePayment> SaleInvoicePayments { get; }
    DbSet<SuspendedSale> SuspendedSales { get; }
    DbSet<RejectedSaleAttempt> RejectedSaleAttempts { get; }
    DbSet<Discount> Discounts { get; }
    DbSet<Promotion> Promotions { get; }
    DbSet<PromotionBranch> PromotionBranches { get; }
    DbSet<ReturnInvoice> ReturnInvoices { get; }
    DbSet<ReturnInvoiceItem> ReturnInvoiceItems { get; }
    DbSet<ReturnInvoicePayment> ReturnInvoicePayments { get; }

    // Finance
    DbSet<Expense> Expenses { get; }
    DbSet<CapitalTransaction> CapitalTransactions { get; }
    DbSet<ExpenseType> ExpenseTypes { get; }
    DbSet<Employee> Employees { get; }
    DbSet<EmployeePayment> EmployeePayments { get; }

    // Payments
    DbSet<PaymentMethod> PaymentMethods { get; }

    // Cash Management
    DbSet<CashDrawerLog> CashDrawerLogs { get; }
    DbSet<CashClosing> CashClosings { get; }
    DbSet<CashClosingVarianceNote> CashClosingVarianceNotes { get; }
    DbSet<DrawerOpenEvent> DrawerOpenEvents { get; }
    DbSet<Partner> Partners { get; }
    DbSet<PartnerWithdrawal> PartnerWithdrawals { get; }
    DbSet<PartnerReinvestment> PartnerReinvestments { get; }
    DbSet<PartnerReinvestmentReversal> PartnerReinvestmentReversals { get; }
    DbSet<PartnerOtpChallenge> PartnerOtpChallenges { get; }
    DbSet<PartnerMonthlyStatement> PartnerMonthlyStatements { get; }
    DbSet<PartnerStatementLine> PartnerStatementLines { get; }
    DbSet<OwnerReceivableEntry> OwnerReceivableEntries { get; }

    // Customers
    DbSet<Customer> Customers { get; }
    DbSet<Complaint> Complaints { get; }
    DbSet<TelegramChatLink> TelegramChatLinks { get; }
    DbSet<CustomerOtpCode> CustomerOtpCodes { get; }
    DbSet<CustomerDeviceToken> CustomerDeviceTokens { get; }
    DbSet<CustomerLoyaltyPointsEntry> CustomerLoyaltyPointsEntries { get; }

    // Ordering (تطبيق الزبائن - أساس، راجع نقاش صاحب المشروع)
    DbSet<Order> Orders { get; }
    DbSet<OrderItem> OrderItems { get; }
    DbSet<OrderDelivery> OrderDeliveries { get; }
    DbSet<Coupon> Coupons { get; }
    DbSet<CouponRedemption> CouponRedemptions { get; }

    // Settings
    DbSet<SystemSetting> SystemSettings { get; }
    DbSet<UserSetting> UserSettings { get; }
    DbSet<NotificationSetting> NotificationSettings { get; }

    // Notifications
    DbSet<Notification> Notifications { get; }
    DbSet<NotificationLog> NotificationLogs { get; }

    // Audit
    DbSet<AuditLog> AuditLogs { get; }

    // Common
    DbSet<BranchDocumentSequence> BranchDocumentSequences { get; }

    // Backups
    DbSet<DatabaseBackup> DatabaseBackups { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}
