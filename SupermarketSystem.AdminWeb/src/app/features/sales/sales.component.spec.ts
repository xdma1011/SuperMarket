import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { SalesComponent } from './sales.component';
import { ApiClient } from '../../core/api/api-client.service';

describe('SalesComponent', () => {
  let fixture: ComponentFixture<SalesComponent>;
  let component: SalesComponent;
  let apiClientSpy: jasmine.SpyObj<ApiClient>;

  beforeEach(async () => {
    apiClientSpy = jasmine.createSpyObj('ApiClient', ['get', 'post']);
    apiClientSpy.get.and.returnValue(of({ items: [], totalCount: 0 }));

    await TestBed.configureTestingModule({
      imports: [SalesComponent],
      providers: [{ provide: ApiClient, useValue: apiClientSpy }]
    }).compileComponents();

    fixture = TestBed.createComponent(SalesComponent);
    component = fixture.componentInstance;
  });

  it('يُنشأ المكوّن بنجاح', () => {
    expect(component).toBeTruthy();
  });

  describe('loadInvoices', () => {
    it('يحمّل الفواتير ويحدّث totalCount', async () => {
      apiClientSpy.get.and.returnValue(
        of({ items: [{ id: 's1', invoiceNumber: 'INV-1', statusCode: 1, statusTitle: 'مكتملة', totalAmount: 10, totalPaidAmount: 10, totalReturnedAmount: 0, remainingDebt: 0, createdAtUtc: '', customerName: null, customerPhone: null }], totalCount: 1 })
      );

      await component.loadInvoices();

      expect(component.invoices().length).toBe(1);
      expect(component.totalCount()).toBe(1);
    });

    it('يعرض رسالة خطأ عربية واضحة عند فشل تحميل الفواتير', async () => {
      apiClientSpy.get.and.returnValue(throwError(() => new Error('network')));

      await component.loadInvoices();

      expect(component.errorMessage()).toBe('تعذّر تحميل الفواتير.');
    });
  });

  it('فشل تحميل ملخّص المبيعات لا يمنع عرض جدول الفواتير', async () => {
    apiClientSpy.get.and.callFake(((controller: string) => {
      if (controller === 'reports') return throwError(() => new Error('reports down'));
      return of({ items: [], totalCount: 0 });
    }) as unknown as typeof apiClientSpy.get);

    fixture.detectChanges();
    await fixture.whenStable();

    expect(component.summary()).toBeNull();
    expect(component.errorMessage()).toBeNull();
  });

  describe('onSearchChange', () => {
    it('يحدّث البحث ويرجّع لصفحة 1 ويعيد التحميل', () => {
      component.pageNumber.set(3);
      apiClientSpy.get.calls.reset();

      component.onSearchChange('INV');

      expect(component.searchQuery()).toBe('INV');
      expect(component.pageNumber()).toBe(1);
      expect(apiClientSpy.get).toHaveBeenCalled();
    });
  });

  describe('onPageChanged', () => {
    it('يحدّث رقم وحجم الصفحة ويعيد التحميل', () => {
      apiClientSpy.get.calls.reset();

      component.onPageChanged({ pageNumber: 2, pageSize: 50 });

      expect(component.pageNumber()).toBe(2);
      expect(component.pageSize()).toBe(50);
      expect(apiClientSpy.get).toHaveBeenCalled();
    });
  });

  describe('remainingDebt وتسديد الدفعة', () => {
    const sampleInvoice = {
      id: 's1', invoiceNumber: 'INV-1', statusCode: 1, statusTitle: 'مكتملة',
      totalAmount: 100, totalPaidAmount: 40, totalReturnedAmount: 0, remainingDebt: 60,
      createdAtUtc: '', customerName: 'زبون', customerPhone: '0790000000'
    };

    it('remainingDebt من السيرفر زي ما هو (بيحسب المرتجع والمسترجَع والملغاة)', () => {
      expect(component.remainingDebt(sampleInvoice)).toBe(60);
    });

    it('بيع لموظف من راتبه: اسمه بيبين، وما في تسديد دفعة من هون', () => {
      apiClientSpy.get.and.returnValue(of({ items: [], totalCount: 0 }));
      fixture.detectChanges();
      component.invoices.set([{ ...sampleInvoice, customerName: null, employeeName: 'موظف تجربة', isDeductedFromSalary: true }]);
      fixture.detectChanges();

      const row = (fixture.nativeElement as HTMLElement).querySelector('tbody tr')!;
      expect(component.remainingDebt(component.invoices()[0])).toBe(0);
      expect(row.textContent).toContain('موظف تجربة');
      expect(row.textContent).toContain('من راتبه');
      expect(row.textContent).not.toContain('تسديد دفعة');
    });

    it('الفاتورة الملغاة ما بتنكتب عليها "مسدَّدة" بعمود الدين', () => {
      apiClientSpy.get.and.returnValue(of({ items: [], totalCount: 0 }));
      fixture.detectChanges();
      component.invoices.set([{ ...sampleInvoice, statusCode: 2, statusTitle: 'ملغاة', totalPaidAmount: 0, remainingDebt: 0 }]);
      fixture.detectChanges();

      const debtCell = (fixture.nativeElement as HTMLElement).querySelectorAll('tbody tr td')[4]; // بعد عمود الكاشير
      expect(debtCell.textContent).not.toContain('مسدَّدة');
      expect(debtCell.textContent?.trim()).toBe('—');
    });

    it('فاتورة مسدَّدة ما بتنكتب عليها "مسدَّدة" بكل صف (تشويش) - شرطة بس', () => {
      apiClientSpy.get.and.returnValue(of({ items: [], totalCount: 0 }));
      fixture.detectChanges();
      component.invoices.set([{ ...sampleInvoice, totalPaidAmount: sampleInvoice.totalAmount, remainingDebt: 0 }]);
      fixture.detectChanges();

      const debtCell = (fixture.nativeElement as HTMLElement).querySelectorAll('tbody tr td')[4];
      expect(debtCell.textContent?.trim()).toBe('—');
    });

    it('openPaymentModal يفتح النافذة ويقترح كامل الدين المتبقي', () => {
      component.openPaymentModal(sampleInvoice);

      expect(component.paymentModalOpen()).toBeTrue();
      expect(component.paymentAmount).toBe(60);
    });

    it('يرفض بلا مبلغ صالح أو طريقة دفع', async () => {
      component.openPaymentModal(sampleInvoice);
      component.paymentAmount = 0;

      await component.submitPayment();

      expect(component.paymentError()).toBe('حدّد مبلغًا موجبًا وطريقة دفع.');
      expect(apiClientSpy.post).not.toHaveBeenCalled();
    });

    it('يرفض مبلغًا أكبر من الدين المتبقي', async () => {
      component.openPaymentModal(sampleInvoice);
      component.paymentAmount = 999;
      component.paymentMethodId = 'pm1';

      await component.submitPayment();

      expect(component.paymentError()).toBe('المبلغ أكبر من الدين المتبقي على هذه الفاتورة.');
      expect(apiClientSpy.post).not.toHaveBeenCalled();
    });

    it('يسجّل الدفعة بنجاح ويغلق النافذة', async () => {
      component.openPaymentModal(sampleInvoice);
      component.paymentMethodId = 'pm1';
      apiClientSpy.post.and.returnValue(of({}));

      await component.submitPayment();

      expect(component.paymentModalOpen()).toBeFalse();
    });

    it('يعرض رسالة الخطأ التفصيلية من الباك إند لو موجودة', async () => {
      component.openPaymentModal(sampleInvoice);
      component.paymentMethodId = 'pm1';
      apiClientSpy.post.and.returnValue(throwError(() => ({ error: { detail: 'المبلغ غير صالح.' } })));

      await component.submitPayment();

      expect(component.paymentError()).toBe('المبلغ غير صالح.');
    });
  });

  describe('statusTone', () => {
    it('يرجّع red لحالة ملغاة (2)', () => {
      expect(component.statusTone(2)).toBe('red');
    });

    it('يرجّع accent لحالة إرجاع جزئي (3) أو كامل (4)', () => {
      expect(component.statusTone(3)).toBe('accent');
      expect(component.statusTone(4)).toBe('accent');
    });

    it('يرجّع green لحالة مكتملة (1) أو أي قيمة أخرى غير معروفة', () => {
      expect(component.statusTone(1)).toBe('green');
      expect(component.statusTone(99)).toBe('green');
    });
  });

  describe('فلاتر المبيعات (28/9/2026)', () => {
    it('بيبعت من/إلى كأيام محلية كاملة + الكاشير + طريقة الدفع، ومن أول صفحة', async () => {
      apiClientSpy.get.and.returnValue(of({ items: [], totalCount: 0 }));
      component.pageNumber.set(3);
      component.fromDate = '2026-09-01';
      component.toDate = '2026-09-28';
      component.cashierUserId = 'u1';
      component.filterPaymentMethodId = 'pm1';

      component.onFiltersChanged();
      await fixture.whenStable();

      const query = apiClientSpy.get.calls.mostRecent().args[3] as Record<string, unknown>;
      expect(component.pageNumber()).toBe(1);
      // أيام كاملة بتوقيت المحل (+3 افتراضيًا)، مش توقيت الجهاز.
      expect(query['fromUtc']).toBe('2026-08-31T21:00:00.000Z');
      expect(query['toUtc']).toBe('2026-09-28T20:59:59.999Z');
      expect(query['cashierUserId']).toBe('u1');
      expect(query['paymentMethodId']).toBe('pm1');
      expect(component.hasFilters).toBeTrue();
    });

    it('مسح الفلاتر بيرجّع الكل', async () => {
      apiClientSpy.get.and.returnValue(of({ items: [], totalCount: 0 }));
      component.fromDate = '2026-09-01';
      component.cashierUserId = 'u1';

      component.clearFilters();
      await fixture.whenStable();

      const query = apiClientSpy.get.calls.mostRecent().args[3] as Record<string, unknown>;
      expect(query['fromUtc']).toBeUndefined();
      expect(query['cashierUserId']).toBeUndefined();
      expect(component.hasFilters).toBeFalse();
    });

    it('كبسة على فاتورة بتعرض أصنافها، وكبسة تانية بتسكّرها', async () => {
      apiClientSpy.get.and.returnValue(of({ items: [{ saleInvoiceItemId: 'i1', productName: 'حليب', quantity: 2, quantityReturned: 0, unitPriceSnapshot: 1.25, lineTotal: 2.5 }] }));
      const row = { id: 's1', invoiceNumber: 'SI-1', statusCode: 1, statusTitle: 'مكتملة', totalAmount: 2.5, totalPaidAmount: 2.5, totalReturnedAmount: 0, remainingDebt: 0, createdAtUtc: '', customerName: null, customerPhone: null };

      await component.toggleDetails(row);
      expect(component.expandedId()).toBe('s1');
      expect(component.expandedItems()?.[0].productName).toBe('حليب');

      await component.toggleDetails(row);
      expect(component.expandedId()).toBeNull();
    });
  });

  it('تصدير الفواتير: نفس الفلاتر، والملغاة برّا المجاميع، وحد أقصى للعدد', async () => {
    const invoice = (id: string, statusCode: number, totalAmount: number) => ({
      id, invoiceNumber: id, statusCode, statusTitle: 'x', totalAmount, totalPaidAmount: totalAmount, totalReturnedAmount: 0, createdAtUtc: '2026-09-01T10:00:00Z', customerName: null, customerPhone: null, remainingDebt: 0
    });
    apiClientSpy.get.and.returnValue(of({ items: [invoice('1', 1, 0.1), invoice('2', 1, 0.2), invoice('3', 2, 99)], totalCount: 3 }));
    component.cashierUserId = 'c1';
    const table = await component.invoicesExport();
    if (typeof table === 'string') return fail(table);
    expect(apiClientSpy.get.calls.mostRecent().args[3]).toEqual(jasmine.objectContaining({ cashierUserId: 'c1', pageSize: 500 }));
    expect(table.rows.length).toBe(3);
    expect(table.totals[0].value).toBe(2);
    expect(table.totals[1].value).toBe(0.3);
    component.totalCount.set(20_001);
    expect(await component.invoicesExport()).toContain('ضيّق الفترة');
  });
});
