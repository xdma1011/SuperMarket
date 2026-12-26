import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ApiClient } from '../../core/api/api-client.service';
import { PermissionsService } from '../../core/services/permissions.service';
import { GlobalSearchComponent } from './global-search.component';

describe('GlobalSearchComponent', () => {
  let fixture: ComponentFixture<GlobalSearchComponent>;
  let component: GlobalSearchComponent;
  let api: jasmine.SpyObj<ApiClient>;
  let allowed: (code: string) => boolean;

  const hit = { type: 'product', typeLabel: 'صنف', id: 'p1', title: 'سكر', subtitle: null, link: '/catalog?search=x' };
  const wait = (ms: number) => new Promise(resolve => setTimeout(resolve, ms));

  beforeEach(async () => {
    allowed = () => true;
    api = jasmine.createSpyObj('ApiClient', ['get']);
    api.get.and.returnValue(of({ hits: [hit] }));
    await TestBed.configureTestingModule({
      imports: [GlobalSearchComponent],
      providers: [
        provideRouter([]),
        { provide: ApiClient, useValue: api },
        { provide: PermissionsService, useValue: { has: (code: string) => allowed(code) } }
      ]
    }).compileComponents();
    fixture = TestBed.createComponent(GlobalSearchComponent);
    component = fixture.componentInstance;
  });

  it('حرف واحد: صفحات محلية بس، بلا طلب للسيرفر', async () => {
    component.onInput('ج');
    await wait(400);
    expect(component.localHits().length).toBeGreaterThan(0);
    expect(api.get).not.toHaveBeenCalled();
  });

  it('الصفحات أول شي وبلا حساسية للهمزة والتاء المربوطة، وEnter بيفتح أول نتيجة', () => {
    const navigate = spyOn(TestBed.inject(Router), 'navigateByUrl').and.resolveTo(true);
    component.onInput('الجرد');
    expect(component.hits()[0].type).toBe('page');
    component.goToActive();
    expect(navigate).toHaveBeenCalledWith('/stocktakes');
    expect(component.query()).toBe('');
    expect(component.open()).toBeFalse();
  });

  it('صفحة بلا صلاحية ما بتطلع، ولا التقارير', async () => {
    allowed = () => false;
    component.onInput('ارباح');
    await wait(50);
    expect(component.localHits().filter(h => h.type === 'report')).toEqual([]);
    component.onInput('المبيعات');
    expect(component.localHits().some(h => h.link === '/sales')).toBeFalse();
  });

  it('التقارير بتطلع بالاسم وبتفتح التقرير نفسه', async () => {
    component.onInput('هامش الربح');
    await wait(200);
    expect(component.localHits().some(h => h.type === 'report' && h.link === '/reports?report=product-margin')).toBeTrue();
  });

  it('خانة الفواتير بتسأل عن المستندات بس وبلا صفحات', async () => {
    component.kind = 'documents';
    component.onInput('المبيعات');
    await wait(400);
    expect(api.get.calls.mostRecent().args as unknown[]).toEqual(['search', '', undefined, { q: 'المبيعات', documents: true }]);
    expect(component.localHits()).toEqual([]);
    expect(component.serverHits().length).toBe(1);
  });

  it('النتائج بتنرسم بالمبلغ والتاريخ', async () => {
    api.get.and.returnValue(of({ hits: [hit, { type: 'sale', typeLabel: 'بيع', id: 's1', title: 'SI-1', subtitle: 'زبون', link: '/sales?search=SI-1', amount: 1234.5, atUtc: '2026-01-02T10:00:00Z' }] }));
    component.onInput('SI');
    await wait(400);
    fixture.detectChanges();
    const rows = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.hit')).map(r => r.textContent ?? '');
    expect(rows.length).toBe(component.hits().length);
    expect(rows[rows.length - 1]).toContain('1,234.500');
    expect(rows[rows.length - 1]).toContain('2026-01-02');
  });

  it('فشل السيرفر بيبين كفشل مش "ما في نتائج"', async () => {
    api.get.and.returnValue(throwError(() => new Error('network')));
    component.onInput('سكر');
    await wait(400);
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('تعذّر البحث');
  });

  it('المسح السريع بيلغي الطلب المؤجّل', async () => {
    component.onInput('سكر');
    component.clear();
    await wait(400);
    expect(api.get).not.toHaveBeenCalled();
    expect(component.hits()).toEqual([]);
  });
});
