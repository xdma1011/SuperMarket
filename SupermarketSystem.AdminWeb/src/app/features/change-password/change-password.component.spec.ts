import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { ApiClient } from '../../core/api/api-client.service';
import { ChangePasswordComponent } from './change-password.component';

describe('ChangePasswordComponent', () => {
  let fixture: ComponentFixture<ChangePasswordComponent>;
  let component: ChangePasswordComponent;
  let api: jasmine.SpyObj<ApiClient>;

  beforeEach(async () => {
    api = jasmine.createSpyObj('ApiClient', ['get', 'post', 'delete']);
    api.get.and.returnValue(of([]));
    api.post.and.returnValue(of(null));
    await TestBed.configureTestingModule({
      imports: [ChangePasswordComponent], providers: [{ provide: ApiClient, useValue: api }]
    }).compileComponents();
    fixture = TestBed.createComponent(ChangePasswordComponent);
    component = fixture.componentInstance;
  });

  function fill(current: string, next: string, confirm: string): void {
    component.currentPassword = current;
    component.newPassword = next;
    component.confirmPassword = confirm;
  }

  it('ما بيبعت لو التأكيد مش مطابق أو الجديدة قصيرة', async () => {
    fill('old', 'secret1', 'secret2');
    await component.submit();
    fill('old', '123', '123');
    await component.submit();
    expect(api.post).not.toHaveBeenCalled();
    expect(component.errorMessage()).toBeTruthy();
  });

  it('بيبعت الحالية والجديدة وبيفضّي الخانات', async () => {
    fill('old', 'secret1', 'secret1');
    await component.submit();
    expect(api.post.calls.mostRecent().args.slice(0, 3) as unknown[])
      .toEqual(['auth', 'change-password', { currentPassword: 'old', newPassword: 'secret1' }]);
    expect(component.successMessage()).toBeTruthy();
    expect(component.currentPassword).toBe('');
  });

  it('بيعرض رسالة السيرفر', async () => {
    api.post.and.returnValue(throwError(() => ({ error: { detail: 'كلمة السر الحالية غلط.' } })));
    fill('bad', 'secret1', 'secret1');
    await component.submit();
    expect(component.errorMessage()).toBe('كلمة السر الحالية غلط.');
  });
});
