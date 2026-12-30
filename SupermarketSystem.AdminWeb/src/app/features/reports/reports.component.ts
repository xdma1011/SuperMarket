import { Component, OnInit, signal, computed, inject } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { ApiClient } from '../../core/api/api-client.service';
import { MAX_PAGE_SIZE, allPages } from '../../core/api/all-pages';
import { isRequestCancelled, latestRequest } from '../../core/api/latest-request';
import { ApiController } from '../../core/api/api-controller.enum';
import { ReportsOperation, PurchaseInvoicesOperation, SalesOperation, BranchesOperation, ProductsOperation } from '../../core/api/operations';
import { PaginationComponent } from '../../shared/components/pagination/pagination.component';
import { REPORT_CONFIGS, ReportConfig, buildReportNav } from './report-configs';
import { ReportTable, exportFileName } from '../../core/export/report-table';
import { buildReportHtml, printReport } from '../../core/export/print-report';
import { downloadXlsx } from '../../core/export/xlsx';
import { AuthService } from '../../core/services/auth.service';
import { BusinessTimeService } from '../../core/services/business-time.service';

interface PagedResult<T> {
  items: T[];
  totalCount: number;
}

interface SalesSummaryPeriodDto {
  fromUtc: string;
  toUtc: string;
  invoiceCount: number;
  totalSales: number;
  totalDiscounts: number;
  totalPromotionDiscounts?: number;
  totalReturnedAmount: number;
  netRevenue: number;
}

interface GetSalesSummaryResponse {
  period: SalesSummaryPeriodDto;
  comparisonPeriod: SalesSummaryPeriodDto | null;
  netRevenueChangePercent: number | null;
}

interface CapitalValueItemDto {
  productId: string;
  productName: string;
  quantityOnHand: number;
  weightedAverageCost: number;
  totalValue: number;
}

interface GetCurrentCapitalValueResponse {
  items: PagedResult<CapitalValueItemDto>;
  totalCapitalValue: number;
  productsExcludedNoCostHistory: number;
}

interface ProductMarginItemDto {
  productId: string;
  productName: string;
  quantitySold: number;
  netRevenue: number;
  cost: number;
  margin: number;
  marginPercent: number | null;
  linesExcludedNoCostHistory: number;
}

interface GetProductMarginReportResponse {
  items: PagedResult<ProductMarginItemDto>;
  totalNetRevenue: number;
  totalCost: number;
  totalMargin: number;
}

interface SupplierDebtDto {
  supplierId: string;
  supplierName: string;
  totalInvoiced: number;
  totalPaid: number;
  remainingDebt: number;
  unpaidInvoiceCount: number;
}

interface GetSupplierDebtsResponse {
  suppliers: SupplierDebtDto[];
  grandTotalDebt: number;
}

interface CustomerDebtDto {
  customerId: string;
  customerName: string;
  totalInvoiced: number;
  totalPaid: number;
  remainingDebt: number;
  unpaidInvoiceCount: number;
}

interface GetCustomerDebtsResponse {
  customers: CustomerDebtDto[];
  grandTotalDebt: number;
}

type SpecialReportId = 'sales-summary' | 'capital-value' | 'supplier-debts' | 'product-margin' | 'customer-debts';

/**
 * كل تقرير عادي بيرندر من REPORT_CONFIGS بلا أي كود خاص. الخمسة الخاصة
 * (ملخّص المبيعات، رأس المال، ديون الموردين، هامش الربح لكل منتج، ديون
 * الزبائن) شكلهم مختلف كليًا، فمعالجان بمنطق منفصل بنفس المكوّن.
 */
@Component({
  selector: 'app-reports',
  standalone: true,
  imports: [CommonModule, FormsModule, PaginationComponent],
  templateUrl: './reports.component.html',
  styleUrl: './reports.component.css'
})
export class ReportsComponent implements OnInit {
  private readonly reportRequest = latestRequest();
  private readonly auth = inject(AuthService);
  private readonly businessTime = inject(BusinessTimeService);

  readonly standardReports = REPORT_CONFIGS;
  /** القائمة الجانبية مقسّمة حسب الموضوع (REPORT_GROUPS). */
  readonly reportNav = buildReportNav();
  readonly activeReportId = signal<string>(REPORT_CONFIGS[0].id);
  private readonly SPECIAL_IDS: SpecialReportId[] = ['sales-summary', 'capital-value', 'supplier-debts', 'product-margin', 'customer-debts'];
  readonly isSpecial = computed(() => this.SPECIAL_IDS.includes(this.activeReportId() as SpecialReportId));

  readonly loading = signal(false);
  readonly errorMessage = signal<string | null>(null);
  /** رسالة التصدير لحالها جنب الأزرار؛ أغلاط التحميل بتضل جوّا التقرير. */
  readonly exportMessage = signal<string | null>(null);

  readonly rows = signal<Record<string, unknown>[]>([]);
  readonly totalCount = signal(0);
  readonly pageNumber = signal(1);
  readonly pageSize = signal(20);

  fromDate = this.defaultFromDate();
  toDate = this.defaultToDate();

  readonly branches = signal<{ id: string; name: string }[]>([]);
  selectedBranchId = '';

  /** لتقرير مقارنة أسعار الموردين - كان بلا أي طريقة تختار منتج، فكان دايمًا يفشل. */
  readonly products = signal<{ id: string; name: string }[]>([]);
  selectedProductId = '';

  readonly salesSummary = signal<GetSalesSummaryResponse | null>(null);
  readonly capitalValue = signal<GetCurrentCapitalValueResponse | null>(null);
  readonly supplierDebts = signal<GetSupplierDebtsResponse | null>(null);
  readonly productMargin = signal<GetProductMarginReportResponse | null>(null);
  readonly customerDebts = signal<GetCustomerDebtsResponse | null>(null);

  constructor(private readonly apiClient: ApiClient) {}

  /** اختياري: الاختبارات بلا Router. "?report=negative-stock" (من الرئيسية/التنبيهات) بيفتح التقرير مباشرة. */
  private readonly route = inject(ActivatedRoute, { optional: true });

  ngOnInit(): void {
    const report = this.route?.snapshot.queryParamMap.get('report');
    const special = ['sales-summary', 'capital-value', 'supplier-debts', 'product-margin', 'customer-debts'];
    if (report && (special.includes(report) || REPORT_CONFIGS.some(r => r.id === report))) this.activeReportId.set(report);
    // تقرير الفرع بيستنى الفروع، وإلا بيفتح على «حدّد فرع» مع إنه الفرع بينختار بعدها بلحظة.
    const branches = this.loadBranches();
    if (this.activeConfig?.requiresBranch) branches.then(() => this.loadActiveReport());
    else this.loadActiveReport();
  }

  private async loadBranches(): Promise<void> {
    try {
      const result = await firstValueFrom(
        allPages<{ items: { id: string; name: string }[] }>(this.apiClient, ApiController.Branches, BranchesOperation.List)
      );
      this.branches.set(result.items);
      if (result.items.length > 0) {
        this.selectedBranchId = this.auth.defaultBranchId(result.items);
      }
    } catch {
      /* فشل تحميل الفروع - التقارير اللي تحتاج فرع بترجّع رسالة خطأ واضحة عند التحميل. */
    }
  }

  get activeConfig(): ReportConfig | undefined {
    return this.standardReports.find(r => r.id === this.activeReportId());
  }

  /** تلفون: التقرير بيفتح تحت القائمة الطويلة - ننزل عليه. */
  async openReport(id: string, content: HTMLElement): Promise<void> {
    await this.selectReport(id);
    if (window.matchMedia('(max-width: 860px)').matches && this.activeReportId() === id) {
      setTimeout(() => content.scrollIntoView({ behavior: 'smooth', block: 'start' }));
    }
  }

  selectReport(id: string): Promise<void> {
    this.exportMessage.set(null);
    this.activeReportId.set(id);
    this.pageNumber.set(1);
    return this.loadActiveReport();
  }

  async loadActiveReport(): Promise<void> {
    const id = this.activeReportId();

    if (id === 'sales-summary') return this.loadSalesSummary();
    if (id === 'capital-value') return this.loadCapitalValue();
    if (id === 'supplier-debts') return this.loadSupplierDebts();
    if (id === 'product-margin') return this.loadProductMargin();
    if (id === 'customer-debts') return this.loadCustomerDebts();
    return this.loadStandardReport();
  }

  private async loadStandardReport(): Promise<void> {
    const config = this.activeConfig;
    if (!config) return;

    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const queryParams: Record<string, string | number> = {
        pageNumber: this.pageNumber(),
        pageSize: this.pageSize()
      };
      if (config.requiresDateRange) {
        queryParams['fromUtc'] = this.rangeStartUtc();
        queryParams['toUtc'] = this.rangeEndUtc();
      }
      if (config.requiresProduct) {
        if (!this.selectedProductId) {
          // تقرير بلا طلب: أي تقرير قبله لسه بيحمّل ما لازم يكتب فوق هالشاشة
          this.reportRequest.cancel();
          await this.ensureProductsLoaded();
          this.errorMessage.set('اختر منتجًا لعرض مقارنة أسعار الموردين.');
          this.rows.set([]);
          this.totalCount.set(0);
          this.loading.set(false);
          return;
        }
        queryParams['productId'] = this.selectedProductId;
      }
      if (config.requiresBranch) {
        if (!this.selectedBranchId) {
          this.reportRequest.cancel();
          this.errorMessage.set('هذا التقرير يحتاج تحديد فرع أولًا.');
          this.rows.set([]);
          this.totalCount.set(0);
          this.loading.set(false);
          return;
        }
        queryParams['branchId'] = this.selectedBranchId;
      }

      const result = await this.reportRequest.run(
        this.apiClient.get<PagedResult<Record<string, unknown>>>(
          ApiController.Reports, config.operation, undefined, queryParams
        )
      );

      this.rows.set(result.items);
      this.totalCount.set(result.totalCount);
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set('تعذّر تحميل التقرير.');
      this.rows.set([]);
      this.totalCount.set(0);
    } finally {
      this.loading.set(false);
    }
  }

  private async loadSalesSummary(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const result = await this.reportRequest.run(
        this.apiClient.get<GetSalesSummaryResponse>(ApiController.Reports, ReportsOperation.SalesSummary, undefined, {
          fromUtc: this.rangeStartUtc(),
          toUtc: this.rangeEndUtc()
        })
      );
      this.salesSummary.set(result);
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set('تعذّر تحميل ملخّص المبيعات.');
      this.salesSummary.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  private async loadCapitalValue(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const result = await this.reportRequest.run(
        this.apiClient.get<GetCurrentCapitalValueResponse>(
          ApiController.Reports, ReportsOperation.CurrentCapitalValue, undefined,
          { pageNumber: this.pageNumber(), pageSize: this.pageSize() }
        )
      );
      this.capitalValue.set(result);
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set('تعذّر تحميل تقرير رأس المال.');
      this.capitalValue.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  private async loadProductMargin(): Promise<void> {
    if (!this.selectedBranchId) {
      this.reportRequest.cancel();
      this.errorMessage.set('هذا التقرير يحتاج تحديد فرع أولًا.');
      this.productMargin.set(null);
      return;
    }

    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const result = await this.reportRequest.run(
        this.apiClient.get<GetProductMarginReportResponse>(
          ApiController.Reports, ReportsOperation.ProductMargin, undefined,
          {
            pageNumber: this.pageNumber(),
            pageSize: this.pageSize(),
            branchId: this.selectedBranchId,
            fromUtc: this.rangeStartUtc(),
            toUtc: this.rangeEndUtc()
          }
        )
      );
      this.productMargin.set(result);
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set('تعذّر تحميل تقرير هامش الربح لكل منتج.');
      this.productMargin.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  private async loadSupplierDebts(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const result = await this.reportRequest.run(
        this.apiClient.get<GetSupplierDebtsResponse>(
          ApiController.PurchaseInvoices, PurchaseInvoicesOperation.SupplierDebts
        )
      );
      this.supplierDebts.set(result);
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set('تعذّر تحميل تقرير ديون الموردين.');
      this.supplierDebts.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  private async loadCustomerDebts(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const result = await this.reportRequest.run(
        this.apiClient.get<GetCustomerDebtsResponse>(
          ApiController.Sales, SalesOperation.CustomerDebts
        )
      );
      this.customerDebts.set(result);
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.errorMessage.set('تعذّر تحميل تقرير ديون الزبائن.');
      this.customerDebts.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  // ===== إصدار التقرير (23/12/2026): كل الصفوف مش الصفحة المعروضة بس =====

  readonly exporting = signal<'excel' | 'pdf' | null>(null);

  async exportReport(format: 'excel' | 'pdf'): Promise<void> {
    if (this.exporting()) return;
    this.exporting.set(format);
    this.exportMessage.set(null);
    try {
      const table = await this.buildTable();
      if (!table) return;
      if (table.rows.length === 0) {
        this.exportMessage.set('ما في بيانات بهالتقرير لتصديرها.');
        return;
      }
      const name = (extension: string) => exportFileName(table.title, this.businessTime.localDate(), extension);
      if (format === 'excel') {
        downloadXlsx(table, name('xlsx'));
      } else {
        printReport(buildReportHtml(table, this.storeName(), name('pdf').replace(/\.pdf$/, '')));
      }
    } catch {
      this.exportMessage.set('تعذّر تصدير التقرير. جرّب مرة تانية.');
    } finally {
      this.exporting.set(null);
    }
  }

  private storeName(): string {
    try {
      return localStorage.getItem('store.name') ?? '';
    } catch {
      return '';
    }
  }

  private async buildTable(): Promise<ReportTable | null> {
    const id = this.activeReportId();
    const title = this.reportNav.flatMap(g => g.items).find(r => r.id === id)?.title ?? 'تقرير';
    const range = { fromUtc: this.rangeStartUtc(), toUtc: this.rangeEndUtc() };
    // يوم/شهر/سنة: التاريخ بالشرطات بينعكس ترتيبه جوّا سطر عربي.
    const day = (value: string) => value.split('-').reverse().join('/');
    const period = `الفترة: ${day(this.fromDate)} إلى ${day(this.toDate)}`;
    const branch = `الفرع: ${this.branches().find(b => b.id === this.selectedBranchId)?.name ?? '—'}`;
    const issued = `صدر: ${this.businessTime.formatDateTime(new Date()).replace(',', '')}`;

    if (id === 'sales-summary') {
      const { period: p } = await firstValueFrom(
        this.apiClient.get<GetSalesSummaryResponse>(ApiController.Reports, ReportsOperation.SalesSummary, undefined, range));
      return {
        title, details: [period, issued], totals: [],
        columns: [{ label: 'البند', type: 'text' }, { label: 'القيمة', type: 'currency' }],
        rows: [
          ['عدد الفواتير', String(p.invoiceCount)], ['إجمالي المبيعات', p.totalSales], ['الخصومات اليدوية', p.totalDiscounts],
          ['توفير العروض', p.totalPromotionDiscounts ?? 0], ['إجمالي المرتجعات', p.totalReturnedAmount], ['صافي الإيراد', p.netRevenue]
        ]
      };
    }
    if (id === 'capital-value') {
      const { items, first } = await this.allNested<CapitalValueItemDto, GetCurrentCapitalValueResponse>(ReportsOperation.CurrentCapitalValue, {});
      return {
        title, details: [issued],
        totals: [
          { label: 'إجمالي قيمة رأس المال', value: first.totalCapitalValue, type: 'currency' },
          { label: 'أصناف مستثناة (بلا تاريخ تكلفة)', value: first.productsExcludedNoCostHistory, type: 'number' }
        ],
        columns: [
          { label: 'المنتج', type: 'text' }, { label: 'الكمية المتوفرة', type: 'number' },
          { label: 'متوسط التكلفة', type: 'currency' }, { label: 'القيمة الإجمالية', type: 'currency', sum: true }
        ],
        rows: items.map(i => [i.productName, i.quantityOnHand, i.weightedAverageCost, i.totalValue])
      };
    }
    if (id === 'product-margin') {
      if (!this.selectedBranchId) {
        this.exportMessage.set('هذا التقرير يحتاج تحديد فرع أولًا.');
        return null;
      }
      const { items, first } = await this.allNested<ProductMarginItemDto, GetProductMarginReportResponse>(
        ReportsOperation.ProductMargin, { ...range, branchId: this.selectedBranchId });
      return {
        title, details: [branch, period, issued],
        totals: [
          { label: 'صافي الإيراد', value: first.totalNetRevenue, type: 'currency' },
          { label: 'التكلفة', value: first.totalCost, type: 'currency' },
          { label: 'الهامش', value: first.totalMargin, type: 'currency' }
        ],
        columns: [
          { label: 'المنتج', type: 'text' }, { label: 'الكمية المباعة', type: 'number' }, { label: 'الإيراد الصافي', type: 'currency', sum: true },
          { label: 'التكلفة', type: 'currency', sum: true }, { label: 'الهامش', type: 'currency', sum: true }, { label: 'نسبة الهامش', type: 'percent' },
          { label: 'أسطر بلا تكلفة معروفة', type: 'number' }
        ],
        rows: items.map(i => [i.productName, i.quantitySold, i.netRevenue, i.cost, i.margin, i.marginPercent, i.linesExcludedNoCostHistory])
      };
    }
    if (id === 'supplier-debts' || id === 'customer-debts') {
      const suppliers = id === 'supplier-debts';
      const result = suppliers
        ? await firstValueFrom(this.apiClient.get<GetSupplierDebtsResponse>(ApiController.PurchaseInvoices, PurchaseInvoicesOperation.SupplierDebts))
        : await firstValueFrom(this.apiClient.get<GetCustomerDebtsResponse>(ApiController.Sales, SalesOperation.CustomerDebts));
      const rows = 'suppliers' in result
        ? result.suppliers.map(s => ({ ...s, name: s.supplierName }))
        : result.customers.map(c => ({ ...c, name: c.customerName }));
      return {
        title, details: [issued], totals: [{ label: 'إجمالي الديون', value: result.grandTotalDebt, type: 'currency' }],
        columns: [
          { label: suppliers ? 'المورد' : 'الزبون', type: 'text' }, { label: 'إجمالي الفواتير', type: 'currency', sum: true }, { label: 'المدفوع', type: 'currency', sum: true },
          { label: 'المتبقي (الدين)', type: 'currency', sum: true }, { label: 'فواتير غير مسدَّدة', type: 'number' }
        ],
        rows: rows.map(r => [r.name, r.totalInvoiced, r.totalPaid, r.remainingDebt, r.unpaidInvoiceCount])
      };
    }

    const config = this.activeConfig;
    if (!config) return null;
    if (config.requiresProduct && !this.selectedProductId) {
      this.exportMessage.set('اختر منتجًا لعرض مقارنة أسعار الموردين.');
      return null;
    }
    if (config.requiresBranch && !this.selectedBranchId) {
      this.exportMessage.set('هذا التقرير يحتاج تحديد فرع أولًا.');
      return null;
    }
    const result = await firstValueFrom(allPages<PagedResult<Record<string, unknown>>>(this.apiClient, ApiController.Reports, config.operation, {
      ...(config.requiresDateRange ? range : {}),
      ...(config.requiresProduct ? { productId: this.selectedProductId } : {}),
      ...(config.requiresBranch ? { branchId: this.selectedBranchId } : {})
    }));
    return {
      title,
      details: [
        ...(config.requiresBranch ? [branch] : []),
        ...(config.requiresProduct ? [`المنتج: ${this.products().find(p => p.id === this.selectedProductId)?.name ?? '—'}`] : []),
        ...(config.requiresDateRange ? [period] : []), issued
      ],
      totals: [],
      columns: config.columns.map(c => ({ label: c.label, sum: c.sum, type: c.type === 'currency' || c.type === 'number' ? c.type : 'text' })),
      rows: result.items.map(row => config.columns.map(c => {
        const value = row[c.key];
        if (value === null || value === undefined) return null;
        return c.type === 'currency' || c.type === 'number' ? Number(value) : this.formatCell(value, c);
      }))
    };
  }

  /** تقارير صفوفها جوّا `items` والمجاميع جنبها: كل الصفحات، والمجاميع من أول رد. */
  private async allNested<TItem, TResponse extends { items: PagedResult<TItem> }>(
    operation: ReportsOperation, params: Record<string, string>
  ): Promise<{ items: TItem[]; first: TResponse }> {
    const page = (pageNumber: number) => firstValueFrom(
      this.apiClient.get<TResponse>(ApiController.Reports, operation, undefined, { ...params, pageNumber, pageSize: MAX_PAGE_SIZE }));
    const first = await page(1);
    const items = [...first.items.items];
    for (let n = 2; items.length < first.items.totalCount; n++) {
      const next = (await page(n)).items.items;
      if (next.length === 0) break;
      items.push(...next);
    }
    return { items, first };
  }

  onPageChanged(event: { pageNumber: number; pageSize: number }): void {
    this.pageNumber.set(event.pageNumber);
    this.pageSize.set(event.pageSize);
    this.loadActiveReport();
  }

  onDateRangeChanged(): void {
    this.pageNumber.set(1);
    this.loadActiveReport();
  }

  onBranchChanged(): void {
    this.pageNumber.set(1);
    this.loadActiveReport();
  }

  onProductChanged(): void {
    this.pageNumber.set(1);
    this.loadActiveReport();
  }

  private async ensureProductsLoaded(): Promise<void> {
    if (this.products().length > 0) return;
    try {
      const result = await firstValueFrom(
        allPages<{ items: { id: string; name: string }[] }>(this.apiClient, ApiController.Products, ProductsOperation.List)
      );
      this.products.set(result.items);
    } catch {
      /* فشل تحميل المنتجات - رسالة "اختر منتجًا" بتضل ظاهرة. */
    }
  }

  formatCell(value: unknown, column: { type: string; enumMap?: Record<string, string> }): string {
    if (value === null || value === undefined) return '—';

    if (column.type === 'boolean') {
      return value ? 'نعم' : 'لا';
    }
    if (column.type === 'enum' && column.enumMap) {
      return column.enumMap[String(value)] ?? String(value);
    }
    if (column.type === 'currency') {
      return Number(value).toLocaleString('en-US', { minimumFractionDigits: 3, maximumFractionDigits: 3 });
    }
    if (column.type === 'number') {
      return Number(value).toLocaleString('en-US');
    }
    if (column.type === 'date') {
      return this.businessTime.formatDateTime(value as string);
    }
    return String(value);
  }

  /**
   * "من"/"إلى" أيام كاملة بتوقيت المحل (BusinessTimeService - مش توقيت الجهاز)، والفترة بتشمل يوم "إلى" كامل.
   */
  rangeStartUtc(): string {
    return this.businessTime.dayStartUtc(this.fromDate);
  }

  rangeEndUtc(): string {
    return this.businessTime.dayEndUtc(this.toDate);
  }

  private defaultFromDate(): string {
    return this.businessTime.addDays(this.businessTime.localDate(), -30);
  }

  private defaultToDate(): string {
    return this.businessTime.localDate();
  }
}
