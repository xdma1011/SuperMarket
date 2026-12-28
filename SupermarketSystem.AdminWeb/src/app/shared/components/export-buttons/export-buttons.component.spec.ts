import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ApiClient } from '../../../core/api/api-client.service';
import { ExportButtonsComponent } from './export-buttons.component';

describe('ExportButtonsComponent', () => {
  let fixture: ComponentFixture<ExportButtonsComponent>;
  let component: ExportButtonsComponent;
  const text = () => (fixture.nativeElement as HTMLElement).textContent ?? '';

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [ExportButtonsComponent],
      providers: [{ provide: ApiClient, useValue: jasmine.createSpyObj('ApiClient', ['get', 'post']) }]
    });
    fixture = TestBed.createComponent(ExportButtonsComponent);
    component = fixture.componentInstance;
    component.build = async () => 'ضيّق الفترة';
    fixture.detectChanges();
  });

  it('سبب من الصفحة، جدول فاضي، وفشل: رسالة واضحة والكبسات بترجع تشتغل', async () => {
    await component.run('excel');
    fixture.detectChanges();
    expect(text()).toContain('ضيّق الفترة');

    component.build = async () => ({ title: 'ت', details: [], totals: [], columns: [], rows: [] });
    await component.run('pdf');
    fixture.detectChanges();
    expect(text()).toContain('ما في بيانات');

    component.build = () => Promise.reject(new Error('x'));
    await component.run('excel');
    fixture.detectChanges();
    expect(text()).toContain('تعذّر التصدير');
    expect(component.busy()).toBeNull();
  });
});
