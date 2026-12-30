import { ComponentFixture, TestBed } from '@angular/core/testing';
import { delay, of, throwError } from 'rxjs';
import { ReportsComponent } from './reports.component';
import { ApiClient } from '../../core/api/api-client.service';

describe('ReportsComponent', () => {
  let fixture: ComponentFixture<ReportsComponent>;
  let component: ReportsComponent;
  let apiClientSpy: jasmine.SpyObj<ApiClient>;

  beforeEach(async () => {
    apiClientSpy = jasmine.createSpyObj('ApiClient', ['get']);
    apiClientSpy.get.and.returnValue(of({ items: [], totalCount: 0 }));

    await TestBed.configureTestingModule({
      imports: [ReportsComponent],
      providers: [{ provide: ApiClient, useValue: apiClientSpy }]
    }).compileComponents();

    fixture = TestBed.createComponent(ReportsComponent);
    component = fixture.componentInstance;
  });

  it('يُنشأ المكوّن بنجاح ويبدأ بأول تقرير من REPORT_CONFIGS نشِطًا', () => {
    expect(component).toBeTruthy();
    expect(component.activeReportId()).toBe(component.standardReports[0].id);
  });

  it('يختار أول فرع تلقائيًا عند تحميل الفروع', async () => {
    apiClientSpy.get.and.callFake(((controller: string) => {
      if (controller === 'branches') return of({ items: [{ id: 'b1', name: 'الرئيسي' }] });
      return of({ items: [], totalCount: 0 });
    }) as unknown as typeof apiClientSpy.get);

    fixture.detectChanges();
    await fixture.whenStable();

    expect(component.selectedBranchId).toBe('b1');
  });

  it('رابط لتقرير فرع بيستنى الفروع وبيفتح التقرير بدل «حدّد فرع»', async () => {
    const report = component.standardReports.find(r => r.requiresBranch)!;
    component.activeReportId.set(report.id);
    apiClientSpy.get.and.callFake(((controller: string) =>
      controller === 'branches' ? of({ items: [{ id: 'b1', name: 'الرئيسي' }] }).pipe(delay(5)) : of({ items: [{ x: 1 }], totalCount: 1 })) as unknown as typeof apiClientSpy.get);

    fixture.detectChanges();
    await fixture.whenStable();

    expect(component.errorMessage()).toBeNull();
    expect(component.totalCount()).toBe(1);
  });

  describe('isSpecial', () => {
    it('يرجّع true للتقارير الخاصة الأربعة', () => {
      component.activeReportId.set('sales-summary');
      expect(component.isSpecial()).toBeTrue();
      component.activeReportId.set('capital-value');
      expect(component.isSpecial()).toBeTrue();
      component.activeReportId.set('supplier-debts');
      expect(component.isSpecial()).toBeTrue();
      component.activeReportId.set('product-margin');
      expect(component.isSpecial()).toBeTrue();
    });

    it('يرجّع false لأي تقرير عادي', () => {
      component.activeReportId.set('recent-returns');
      expect(component.isSpecial()).toBeFalse();
    });
  });

  describe('activeConfig', () => {
    it('يرجّع إعداد التقرير النشِط الصحيح', () => {
      component.activeReportId.set('negative-stock');
      expect(component.activeConfig?.id).toBe('negative-stock');
    });

    it('يرجّع undefined لتقرير خاص (غير موجود بـstandardReports)', () => {
      component.activeReportId.set('sales-summary');
      expect(component.activeConfig).toBeUndefined();
    });
  });

  describe('selectReport', () => {
    it('يبدّل التقرير النشِط ويرجّع لصفحة 1 ويعيد التحميل', () => {
      component.pageNumber.set(5);
      apiClientSpy.get.calls.reset();

      component.selectReport('negative-stock');

      expect(component.activeReportId()).toBe('negative-stock');
      expect(component.pageNumber()).toBe(1);
      expect(apiClientSpy.get).toHaveBeenCalled();
    });
  });

  describe('loadActiveReport routing', () => {
    it('يحمّل ملخّص المبيعات لتقرير sales-summary', async () => {
      component.activeReportId.set('sales-summary');
      apiClientSpy.get.and.returnValue(
        of({ period: { fromUtc: '', toUtc: '', invoiceCount: 1, totalSales: 10, totalDiscounts: 0, totalReturnedAmount: 0, netRevenue: 10 }, comparisonPeriod: null, netRevenueChangePercent: null })
      );

      await component.loadActiveReport();

      expect(component.salesSummary()).not.toBeNull();
    });

    it('يحمّل تقرير رأس المال لتقرير capital-value', async () => {
      component.activeReportId.set('capital-value');
      apiClientSpy.get.and.returnValue(
        of({ items: { items: [], totalCount: 0 }, totalCapitalValue: 500, productsExcludedNoCostHistory: 0 })
      );

      await component.loadActiveReport();

      expect(component.capitalValue()?.totalCapitalValue).toBe(500);
    });

    it('يحمّل ديون الموردين لتقرير supplier-debts', async () => {
      component.activeReportId.set('supplier-debts');
      apiClientSpy.get.and.returnValue(of({ suppliers: [], grandTotalDebt: 200 }));

      await component.loadActiveReport();

      expect(component.supplierDebts()?.grandTotalDebt).toBe(200);
    });

    it('يحمّل ديون الزبائن لتقرير customer-debts', async () => {
      component.activeReportId.set('customer-debts');
      apiClientSpy.get.and.returnValue(of({ customers: [], grandTotalDebt: 75 }));

      await component.loadActiveReport();

      expect(component.customerDebts()?.grandTotalDebt).toBe(75);
    });

    it('يحمّل تقرير قياسي عادي عبر endpoint التقارير العام', async () => {
      component.activeReportId.set('negative-stock');
      apiClientSpy.get.and.returnValue(of({ items: [{ productName: 'سكر', quantityOnHand: -3 }], totalCount: 1 }));

      await component.loadActiveReport();

      expect(component.rows().length).toBe(1);
    });

    it('يرفض تحميل تقرير يحتاج فرع بلا فرع محدَّد', async () => {
      component.activeReportId.set('reorder-needed');
      component.selectedBranchId = '';

      await component.loadActiveReport();

      expect(component.errorMessage()).toBe('هذا التقرير يحتاج تحديد فرع أولًا.');
      expect(component.rows()).toEqual([]);
    });

    it('يعرض رسالة خطأ عربية واضحة عند فشل تحميل تقرير قياسي', async () => {
      component.activeReportId.set('negative-stock');
      apiClientSpy.get.and.returnValue(throwError(() => new Error('network')));

      await component.loadActiveReport();

      expect(component.errorMessage()).toBe('تعذّر تحميل التقرير.');
    });

    it('يعرض رسالة خطأ عربية واضحة مختلفة عند فشل ملخّص المبيعات', async () => {
      component.activeReportId.set('sales-summary');
      apiClientSpy.get.and.returnValue(throwError(() => new Error('network')));

      await component.loadActiveReport();

      expect(component.errorMessage()).toBe('تعذّر تحميل ملخّص المبيعات.');
    });

    it('يحمّل تقرير هامش الربح لكل منتج لتقرير product-margin', async () => {
      component.activeReportId.set('product-margin');
      component.selectedBranchId = 'b1';
      apiClientSpy.get.and.returnValue(
        of({ items: { items: [], totalCount: 0 }, totalNetRevenue: 100, totalCost: 60, totalMargin: 40 })
      );

      await component.loadActiveReport();

      expect(component.productMargin()?.totalMargin).toBe(40);
    });

    it('يرفض تحميل تقرير هامش الربح بلا فرع محدَّد', async () => {
      component.activeReportId.set('product-margin');
      component.selectedBranchId = '';

      await component.loadActiveReport();

      expect(component.errorMessage()).toBe('هذا التقرير يحتاج تحديد فرع أولًا.');
      expect(component.productMargin()).toBeNull();
    });

    it('يعرض رسالة خطأ عربية واضحة عند فشل تحميل تقرير هامش الربح', async () => {
      component.activeReportId.set('product-margin');
      component.selectedBranchId = 'b1';
      apiClientSpy.get.and.returnValue(throwError(() => new Error('network')));

      await component.loadActiveReport();

      expect(component.errorMessage()).toBe('تعذّر تحميل تقرير هامش الربح لكل منتج.');
    });
  });

  describe('onPageChanged / onDateRangeChanged / onBranchChanged', () => {
    it('onPageChanged يحدّث الصفحة ويعيد التحميل', () => {
      apiClientSpy.get.calls.reset();
      component.onPageChanged({ pageNumber: 3, pageSize: 50 });
      expect(component.pageNumber()).toBe(3);
      expect(apiClientSpy.get).toHaveBeenCalled();
    });

    it('onDateRangeChanged يرجّع لصفحة 1 ويعيد التحميل', () => {
      component.pageNumber.set(4);
      apiClientSpy.get.calls.reset();
      component.onDateRangeChanged();
      expect(component.pageNumber()).toBe(1);
      expect(apiClientSpy.get).toHaveBeenCalled();
    });

    it('onBranchChanged يرجّع لصفحة 1 ويعيد التحميل', () => {
      component.pageNumber.set(4);
      apiClientSpy.get.calls.reset();
      component.onBranchChanged();
      expect(component.pageNumber()).toBe(1);
      expect(apiClientSpy.get).toHaveBeenCalled();
    });
  });

  describe('formatCell', () => {
    it('يرجّع "—" لقيمة null أو undefined', () => {
      expect(component.formatCell(null, { type: 'text' })).toBe('—');
      expect(component.formatCell(undefined, { type: 'text' })).toBe('—');
    });

    it('يترجم قيمة enum عبر enumMap', () => {
      expect(component.formatCell('Defective', { type: 'enum', enumMap: { CustomerChangedMind: 'غيّر رأيه', Defective: 'تالف/معيب' } })).toBe('تالف/معيب');
    });

    it('مقارنة أسعار الموردين ما بتطلب التقرير قبل اختيار منتج، وبعد الاختيار بتبعت productId', async () => {
      apiClientSpy.get.calls.reset();
      apiClientSpy.get.and.returnValue(of({ items: [{ id: 'p1', name: 'حليب' }], totalCount: 1 }));
      component.activeReportId.set('supplier-price-comparison');
      await component.loadActiveReport();

      const reportCallsBefore = apiClientSpy.get.calls.all().filter(c => c.args[1] === 'suppliers/price-comparison');
      expect(reportCallsBefore.length).toBe(0);
      expect(component.errorMessage()).toBe('اختر منتجًا لعرض مقارنة أسعار الموردين.');
      expect(component.products().length).toBe(1);

      component.selectedProductId = 'p1';
      await component.loadActiveReport();

      const reportCall = apiClientSpy.get.calls.all().find(c => c.args[1] === 'suppliers/price-comparison');
      expect((reportCall?.args[3] as Record<string, unknown>)['productId']).toBe('p1');
    });

    it('فترة التقرير بتشمل يوم "إلى" كامل بتوقيت المحل (+3 افتراضيًا) - مش توقيت الجهاز', () => {
      component.fromDate = '2026-09-24';
      component.toDate = '2026-09-24';
      expect(component.rangeStartUtc()).toBe('2026-09-23T21:00:00.000Z');
      expect(component.rangeEndUtc()).toBe('2026-09-24T20:59:59.999Z');
      // بيعة الساعة 11:30 بليل بتوقيت المحل (20:30 UTC) جوّا يوم 24
      const lateEvening = new Date('2026-09-24T20:30:00Z');
      expect(new Date(component.rangeStartUtc()) <= lateEvening && lateEvening <= new Date(component.rangeEndUtc())).toBeTrue();
    });

    it('يترجم القيمة المنطقية لنعم/لا', () => {
      expect(component.formatCell(true, { type: 'boolean' })).toBe('نعم');
      expect(component.formatCell(false, { type: 'boolean' })).toBe('لا');
    });

    it('يرجّع القيمة الخام كنص لو enum بلا خريطة مطابقة', () => {
      expect(component.formatCell('Unknown', { type: 'enum', enumMap: { Defective: 'تالف/معيب' } })).toBe('Unknown');
    });

    it('ينسّق القيمة المالية بثلاث منازل (فلس)', () => {
      expect(component.formatCell(1000, { type: 'currency' })).toBe('1,000.000');
    });

    it('ينسّق الرقم بلا منازل عشرية إجبارية', () => {
      expect(component.formatCell(1000, { type: 'number' })).toBe('1,000');
    });

    it('يرجّع نص عادي لأي نوع آخر (text)', () => {
      expect(component.formatCell('نص حر', { type: 'text' })).toBe('نص حر');
    });
  });

  describe('تقسيم التقارير حسب الموضوع', () => {
    it('كل تقرير (العادي والخاص) بيبين مرة وحدة بالزبط، وبلا "أخرى" هلق', () => {
      const ids = component.reportNav.flatMap(g => g.items.map(i => i.id));
      const expected = ['sales-summary', 'capital-value', 'supplier-debts', 'product-margin', 'customer-debts', ...component.standardReports.map(r => r.id)];
      expect([...ids].sort()).toEqual([...expected].sort());
      expect(new Set(ids).size).toBe(ids.length);
      expect(component.reportNav.map(g => g.title)).not.toContain('أخرى');
    });

    it('المجموعات بالعربي وأول مجموعة المبيعات', () => {
      expect(component.reportNav[0].title).toBe('المبيعات');
      expect(component.reportNav[0].items[0]).toEqual({ id: 'sales-summary', title: 'ملخّص المبيعات' });
    });
  });

  describe('تصدير', () => {
    it('كل الصفوف مش الصفحة المعروضة بس، والأرقام أرقام', async () => {
      component.selectedBranchId = 'b1';
      component.activeReportId.set('recent-returned-items');
      const config = component.activeConfig!;
      expect(config).toBeTruthy();
      const row = Object.fromEntries(config.columns.map(c => [c.key, c.type === 'number' || c.type === 'currency' ? 2 : c.type === 'date' ? '2026-01-01T10:00:00Z' : 'x']));
      apiClientSpy.get.and.callFake(((_c: string, _o: string, _p: unknown, q: { pageNumber?: number }) =>
        of({ items: q.pageNumber === 2 ? [row] : [row, row], totalCount: 3 })) as never);

      const table = await (component as unknown as { buildTable(): Promise<{ rows: unknown[][]; columns: { type: string }[] }> }).buildTable();

      expect(table.rows.length).toBe(3);
      table.columns.forEach((c, i) => expect(typeof table.rows[0][i]).toBe(c.type === 'text' ? 'string' : 'number'));
    });

    it('تقرير فاضي: رسالة بدل ملف فاضي', async () => {
      component.activeReportId.set('recent-returned-items');
      await component.exportReport('excel');
      expect(component.exportMessage()).toContain('ما في بيانات');
      expect(component.exporting()).toBeNull();
    });
  });
});
