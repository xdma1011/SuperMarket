import { Routes } from '@angular/router';
import { authGuard } from './core/guards/auth.guard';
import { redirectIfAuthenticatedGuard } from './core/guards/redirect-if-authenticated.guard';
import { requirePermissionGuard } from './core/guards/require-permission.guard';

export const routes: Routes = [
  {
    path: 'login',
    canActivate: [redirectIfAuthenticatedGuard],
    loadComponent: () => import('./auth/login/login.component').then(m => m.LoginComponent)
  },
  {
    path: '',
    loadComponent: () => import('./layout/shell/shell.component').then(m => m.ShellComponent),
    canActivate: [authGuard],
    children: [
      {
        path: '',
        loadComponent: () => import('./features/dashboard/dashboard.component').then(m => m.DashboardComponent)
      },
      {
        path: 'change-password',
        loadComponent: () => import('./features/change-password/change-password.component').then(m => m.ChangePasswordComponent)
      },
      {
        path: 'sales',
        canActivate: [requirePermissionGuard('Sales.Create')],
        loadComponent: () => import('./features/sales/sales.component').then(m => m.SalesComponent)
      },
      {
        path: 'orders',
        canActivate: [requirePermissionGuard('Sales.Create')],
        loadComponent: () => import('./features/orders/orders.component').then(m => m.OrdersComponent)
      },
      {
        path: 'returns',
        canActivate: [requirePermissionGuard('Returns.Process')],
        loadComponent: () => import('./features/returns/returns.component').then(m => m.ReturnsComponent)
      },
      {
        path: 'purchases',
        canActivate: [requirePermissionGuard('Purchasing.Create')],
        loadComponent: () => import('./features/purchasing/purchasing.component').then(m => m.PurchasingComponent)
      },
      {
        path: 'purchases/upload-invoice',
        canActivate: [requirePermissionGuard('Purchasing.CreateDraft')],
        loadComponent: () =>
          import('./features/purchasing-drafts/upload-invoice-image.component').then(m => m.UploadInvoiceImageComponent)
      },
      {
        path: 'purchases/drafts',
        canActivate: [requirePermissionGuard('Purchasing.Create')],
        loadComponent: () => import('./features/purchasing-drafts/purchasing-drafts.component').then(m => m.PurchasingDraftsComponent)
      },
      {
        path: 'purchases/drafts/:id',
        canActivate: [requirePermissionGuard('Purchasing.Create')],
        loadComponent: () =>
          import('./features/purchasing-drafts/purchasing-draft-detail.component').then(m => m.PurchasingDraftDetailComponent)
      },
      {
        path: 'catalog',
        canActivate: [requirePermissionGuard('Catalog.Manage')],
        loadComponent: () => import('./features/catalog/catalog.component').then(m => m.CatalogComponent)
      },
      {
        path: 'suppliers',
        canActivate: [requirePermissionGuard('Suppliers.Manage')],
        loadComponent: () => import('./features/suppliers/suppliers.component').then(m => m.SuppliersComponent)
      },
      {
        path: 'stocktakes',
        canActivate: [requirePermissionGuard('Stocktake.Manage')],
        loadComponent: () => import('./features/stocktakes/stocktakes.component').then(m => m.StocktakesComponent)
      },
      {
        path: 'stocktakes/:id',
        canActivate: [requirePermissionGuard('Stocktake.Manage')],
        loadComponent: () => import('./features/stocktakes/stocktake-detail.component').then(m => m.StocktakeDetailComponent)
      },
      {
        path: 'reports',
        canActivate: [requirePermissionGuard('Reports.View')],
        loadComponent: () => import('./features/reports/reports.component').then(m => m.ReportsComponent)
      },
      {
        path: 'backup',
        canActivate: [requirePermissionGuard('Backups.Manage')],
        loadComponent: () => import('./features/backup/backup.component').then(m => m.BackupComponent)
      },
      {
        path: 'notifications',
        canActivate: [requirePermissionGuard('Notifications.View')],
        loadComponent: () => import('./features/notifications/notifications.component').then(m => m.NotificationsComponent)
      },
      {
        path: 'rejected-sales',
        canActivate: [requirePermissionGuard('Returns.Review')],
        loadComponent: () => import('./features/rejected-sales/rejected-sales.component').then(m => m.RejectedSalesComponent)
      },
      {
        path: 'reviews',
        canActivate: [requirePermissionGuard('Returns.Review')],
        loadComponent: () => import('./features/reviews/reviews.component').then(m => m.ReviewsComponent)
      },
      {
        path: 'current-stock',
        canActivate: [requirePermissionGuard('Reports.View')],
        loadComponent: () => import('./features/current-stock/current-stock.component').then(m => m.CurrentStockComponent)
      },
      {
        path: 'employees',
        canActivate: [requirePermissionGuard('Finance.Manage')],
        loadComponent: () => import('./features/employees/employees.component').then(m => m.EmployeesComponent)
      },
      {
        path: 'partners',
        canActivate: [requirePermissionGuard('Partners.Manage')],
        loadComponent: () => import('./features/partners/partners.component').then(m => m.PartnersComponent)
      },
      {
        path: 'quick-scan',
        canActivate: [requirePermissionGuard('Sales.Create')],
        loadComponent: () => import('./features/quick-scan/quick-scan.component').then(m => m.QuickScanComponent)
      },
      {
        path: 'complimentary',
        canActivate: [requirePermissionGuard('Inventory.ComplimentaryIssue')],
        loadComponent: () => import('./features/complimentary/complimentary.component').then(m => m.ComplimentaryComponent)
      },
      {
        path: 'waste',
        canActivate: [requirePermissionGuard('Inventory.WasteIssue')],
        loadComponent: () => import('./features/waste/waste.component').then(m => m.WasteComponent)
      },
      {
        path: 'users',
        canActivate: [requirePermissionGuard('Users.Manage')],
        loadComponent: () => import('./features/users/users.component').then(m => m.UsersComponent)
      },
      {
        path: 'sessions',
        canActivate: [requirePermissionGuard('Sessions.Manage')],
        loadComponent: () => import('./features/sessions/sessions.component').then(m => m.SessionsComponent)
      },
      {
        path: 'admin-settings',
        canActivate: [requirePermissionGuard('System.SettingsManage')],
        loadComponent: () => import('./features/admin-settings/admin-settings.component').then(m => m.AdminSettingsComponent)
      },
      {
        path: 'admin-secrets',
        canActivate: [requirePermissionGuard('System.SettingsManage')],
        loadComponent: () => import('./features/admin-secrets/admin-secrets.component').then(m => m.AdminSecretsComponent)
      },
      {
        path: 'driver',
        canActivate: [requirePermissionGuard('Orders.Deliver')],
        loadComponent: () => import('./features/driver/driver.component').then(m => m.DriverComponent)
      },
      {
        path: 'branches',
        canActivate: [requirePermissionGuard('Branches.Manage')],
        loadComponent: () => import('./features/branches/branches.component').then(m => m.BranchesComponent)
      },
      {
        path: 'customers',
        canActivate: [requirePermissionGuard('Customers.Manage')],
        loadComponent: () => import('./features/customers/customers.component').then(m => m.CustomersComponent)
      },
      {
        path: 'coupons',
        canActivate: [requirePermissionGuard('Customers.Manage')],
        loadComponent: () => import('./features/coupons/coupons.component').then(m => m.CouponsComponent)
      },
      {
        path: 'cash-closings',
        canActivate: [requirePermissionGuard('CashClosing.Manage')],
        loadComponent: () => import('./features/cash-closings/cash-closings.component').then(m => m.CashClosingsComponent)
      },
      {
        path: 'units-of-measure',
        canActivate: [requirePermissionGuard('Catalog.Manage')],
        loadComponent: () => import('./features/units-of-measure/units-of-measure.component').then(m => m.UnitsOfMeasureComponent)
      },
      {
        path: 'stock-transfers',
        canActivate: [requirePermissionGuard('StockTransfer.Manage')],
        loadComponent: () => import('./features/stock-transfers/stock-transfers.component').then(m => m.StockTransfersComponent)
      },
      {
        path: 'price-change-requests',
        canActivate: [requirePermissionGuard('Catalog.ChangePriceDirect')],
        loadComponent: () => import('./features/price-change-requests/price-change-requests.component').then(m => m.PriceChangeRequestsComponent)
      },
      {
        path: 'finance',
        canActivate: [requirePermissionGuard('Finance.Manage')],
        loadComponent: () => import('./features/finance/finance.component').then(m => m.FinanceComponent)
      }
    ]
  },
  { path: '**', redirectTo: '' }
];
