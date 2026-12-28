import { ComponentFixture, TestBed } from '@angular/core/testing';
import { SelectFilterComponent, normalizeArabic } from './select-filter.component';

describe('SelectFilterComponent', () => {
  let fixture: ComponentFixture<SelectFilterComponent>;
  let component: SelectFilterComponent;
  let select: HTMLSelectElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({ imports: [SelectFilterComponent] }).compileComponents();
    fixture = TestBed.createComponent(SelectFilterComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();

    select = document.createElement('select');
    for (const label of ['كل الفروع', 'فرع الزرقاء', 'فرع إربد', 'فرع عمّان']) {
      const option = document.createElement('option');
      option.text = label;
      option.value = label;
      select.appendChild(option);
    }
    document.body.appendChild(select);
  });

  afterEach(() => {
    component.close(false);
    select.remove();
    fixture.destroy();
  });

  it('normalizeArabic بيوحّد الهمزات والتاء المربوطة والتشكيل', () => {
    expect(normalizeArabic('إربد')).toBe('اربد');
    expect(normalizeArabic('عمّان')).toBe('عمان');
    expect(normalizeArabic('علبة')).toBe('علبه');
  });

  it('بيفتح على الضغط بالماوس ويعرض كل الخيارات', () => {
    select.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, cancelable: true, pointerType: 'mouse', button: 0 }));
    fixture.detectChanges();

    expect(component.open()).toBeTrue();
    expect(component.filtered().length).toBe(4);
  });

  it('البحث بيفلتر الخيارات بلا حساسية للهمزة', () => {
    component.openFor(select);
    component.onQueryInput('اربد');

    expect(component.filtered().map(o => o.label)).toEqual(['فرع إربد']);
  });

  it('الاختيار بيغيّر قيمة القائمة الأصلية وبيطلق change ويسكّر', () => {
    const changeSpy = jasmine.createSpy('change');
    select.addEventListener('change', changeSpy);

    component.openFor(select);
    component.onQueryInput('الزرقاء');
    component.onSearchKeyDown(new KeyboardEvent('keydown', { key: 'Enter' }));

    expect(select.value).toBe('فرع الزرقاء');
    expect(changeSpy).toHaveBeenCalledTimes(1);
    expect(component.open()).toBeFalse();
  });

  it('ما بيفتح على قائمة معطّلة', () => {
    select.disabled = true;
    select.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, cancelable: true, pointerType: 'mouse', button: 0 }));
    expect(component.open()).toBeFalse();
  });

  function fill(labels: string[]): void {
    select.replaceChildren(...labels.map(label => new Option(label, label)));
  }
  function tap(dy = 0): TouchEvent {
    const at = (y: number) => new Touch({ identifier: 1, target: select, clientX: 50, clientY: y });
    select.dispatchEvent(new TouchEvent('touchstart', { bubbles: true, cancelable: true, touches: [at(50)], changedTouches: [at(50)] }));
    const end = new TouchEvent('touchend', { bubbles: true, cancelable: true, touches: [], changedTouches: [at(50 + dy)] });
    select.dispatchEvent(end);
    return end;
  }

  it('كلمات بأي ترتيب، همزات وأرقام عربية وحرف مكرّر، والأقرب أول', () => {
    fill(['شوكولاتة بالحليب', 'حليب المراعي ١ لتر', 'جبنة بيضا', 'مؤونة']);
    component.openFor(select);
    const search = (q: string) => { component.onQueryInput(q); return component.filtered().map(o => o.label); };
    expect(search('حليب')).toEqual(['حليب المراعي ١ لتر', 'شوكولاتة بالحليب']);
    expect(search('مراعي حلييب 1')).toEqual(['حليب المراعي ١ لتر']);
    expect(search('جبنه بيضاء')).toEqual(['جبنة بيضا']);
    expect(search('مونة')).toEqual(['مؤونة']);
    expect(search('سمك')).toEqual([]);
  });

  it('اللمس: بيفتح لوحة البحث بدل قائمة الجهاز، والتمرير ما بيفتحها، وطلوع الكيبورد ما بيسكّرها', () => {
    expect(tap(60).defaultPrevented).toBeFalse();
    expect(component.open()).toBeFalse();

    expect(tap().defaultPrevented).toBeTrue();
    expect(component.open()).toBeTrue();
    expect(component.sheet()).toBeTrue();
    component.onResize();
    expect(component.open()).toBeTrue();
    component.choose(component.filtered()[2]);
    expect(select.value).toBe('فرع إربد');
    expect(component.open()).toBeFalse();
  });

  it('آلاف الأصناف: بيرسم أول 200 والمختار، والبحث بيوصل للكل', () => {
    fill(Array.from({ length: 5000 }, (_, i) => `صنف ${i}`));
    select.selectedIndex = 4321;
    component.openFor(select);
    expect(component.filtered().length).toBe(201);
    expect(component.filtered()[0].label).toBe('صنف 4321');
    expect(component.hiddenCount()).toBe(4799);
    component.onQueryInput('4999');
    expect(component.filtered().map(o => o.label)).toEqual(['صنف 4999']);
  });

  it('Escape بيسكّر بلا تغيير القيمة', () => {
    component.openFor(select);
    component.onSearchKeyDown(new KeyboardEvent('keydown', { key: 'ArrowDown' }));
    component.onSearchKeyDown(new KeyboardEvent('keydown', { key: 'Escape' }));

    expect(component.open()).toBeFalse();
    expect(select.selectedIndex).toBe(0);
  });
});
