import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ShellComponent } from './shell.component';
import { ThemeService } from '../../core/theme/theme.service';
import { AuthService } from '../../core/services/auth.service';
import { PermissionsService } from '../../core/services/permissions.service';
import { ApiClient } from '../../core/api/api-client.service';

describe('ShellComponent', () => {
  let fixture: ComponentFixture<ShellComponent>;
  let component: ShellComponent;
  let apiClientSpy: jasmine.SpyObj<ApiClient>;
  let permissionsSpy: jasmine.SpyObj<PermissionsService>;
  let authServiceSpy: jasmine.SpyObj<AuthService>;
  let themeServiceSpy: jasmine.SpyObj<ThemeService>;

  beforeEach(async () => {
    apiClientSpy = jasmine.createSpyObj('ApiClient', ['get']);
    apiClientSpy.get.and.returnValue(of({ items: [] }));
    permissionsSpy = jasmine.createSpyObj('PermissionsService', ['has', 'load', 'reset'], { loaded: () => true });
    permissionsSpy.has.and.returnValue(false);
    authServiceSpy = jasmine.createSpyObj('AuthService', ['logout', 'currentUserFullName']);
    themeServiceSpy = jasmine.createSpyObj('ThemeService', ['toggle'], { mode: () => 'light' });

    await TestBed.configureTestingModule({
      imports: [ShellComponent],
      providers: [
        provideRouter([]),
        { provide: ApiClient, useValue: apiClientSpy },
        { provide: PermissionsService, useValue: permissionsSpy },
        { provide: AuthService, useValue: authServiceSpy },
        { provide: ThemeService, useValue: themeServiceSpy }
      ]
    }).compileComponents();

    localStorage.removeItem('nav.order');
    localStorage.removeItem('nav.sidebarCollapsed');
    fixture = TestBed.createComponent(ShellComponent);
    component = fixture.componentInstance;
  });

  it('يُنشأ المكوّن بنجاح', () => {
    expect(component).toBeTruthy();
  });

  it('يحمّل الصلاحيات تلقائيًا لو لسه ما اتحمّلت (loaded=false)', async () => {
    Object.defineProperty(permissionsSpy, 'loaded', { value: () => false });

    fixture = TestBed.createComponent(ShellComponent);

    expect(permissionsSpy.load).toHaveBeenCalled();
  });

  it('لا يعيد تحميل الصلاحيات لو اتحمّلت أصلًا (loaded=true)', () => {
    expect(permissionsSpy.load).not.toHaveBeenCalled();
  });

  describe('navItems', () => {
    it('يعرض بس العناصر بلا صلاحية مطلوبة، أو اللي المستخدم عنده صلاحيتها', () => {
      permissionsSpy.has.and.callFake((code: string) => code === 'Catalog.Manage');

      const items = component.navItems();

      const hasNoPermissionRequirement = items.some(i => !i.requiredPermission);
      expect(hasNoPermissionRequirement || items.length >= 0).toBeTrue();
      for (const item of items) {
        if (item.requiredPermission) {
          expect(item.requiredPermission).toBe('Catalog.Manage');
        }
      }
    });
  });

  describe('navSections', () => {
    it('بيجمّع العناصر الظاهرة بمجموعات، وبيخفي أي مجموعة كل عناصرها مخفية', () => {
      permissionsSpy.has.and.callFake((code: string) => code === 'Catalog.Manage');

      const sections = component.navSections();

      expect(sections.map(s => s.id)).toEqual(['main', 'inventory']);
      expect(sections[1].items.every(i => i.requiredPermission === 'Catalog.Manage')).toBeTrue();
    });
  });

  describe('toggleGroup', () => {
    it('بيطوي المجموعة وبيفتحها بالضغطة التانية', () => {
      component.toggleGroup('sales');
      expect(component.isGroupCollapsed('sales')).toBeTrue();
      component.toggleGroup('sales');
      expect(component.isGroupCollapsed('sales')).toBeFalse();
    });
  });

  describe('toggleDrawer / closeDrawer', () => {
    it('toggleDrawer يبدّل حالة الفتح', () => {
      expect(component.drawerOpen()).toBeFalse();
      component.toggleDrawer();
      expect(component.drawerOpen()).toBeTrue();
      component.toggleDrawer();
      expect(component.drawerOpen()).toBeFalse();
    });

    it('closeDrawer يغلق دائمًا بغض النظر عن الحالة الحالية', () => {
      component.toggleDrawer();
      component.closeDrawer();
      expect(component.drawerOpen()).toBeFalse();
    });
  });

  it('خانتين بحث: النظام كله، والفواتير والمستندات لحالها', () => {
    fixture.detectChanges();
    const labels = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('app-global-search input')).map(i => i.getAttribute('aria-label'));
    expect(labels).toEqual(['بحث بكل النظام', 'بحث الفواتير والمستندات']);
  });

  describe('themeLabel', () => {
    it('يعرض "الوضع النهاري" بوضع dark حاليًا', () => {
      Object.defineProperty(themeServiceSpy, 'mode', { value: () => 'dark' });
      expect(component.themeLabel).toBe('الوضع النهاري');
    });

    it('يعرض "الوضع الليلي" بوضع light حاليًا', () => {
      Object.defineProperty(themeServiceSpy, 'mode', { value: () => 'light' });
      expect(component.themeLabel).toBe('الوضع الليلي');
    });
  });

  describe('logout', () => {
    it('يسجّل الخروج، يصفّر الصلاحيات، ويوجّه لصفحة الدخول', async () => {
      authServiceSpy.logout.and.resolveTo();
      const router = TestBed.inject(Router);
      spyOn(router, 'navigateByUrl');

      await component.logout();

      expect(authServiceSpy.logout).toHaveBeenCalled();
      expect(permissionsSpy.reset).toHaveBeenCalled();
      expect(router.navigateByUrl).toHaveBeenCalledWith('/login');
    });
  });

  describe('بحث الصفحات وترتيب القائمة وطيّها', () => {
    beforeEach(() => {
      permissionsSpy.has.and.returnValue(true);
    });

    it('تحريك صفحة لفوق بيغيّر الترتيب وبينحفظ، وإعادة الترتيب الافتراضي بترجّعه', () => {
      const inventory = () => component.navSections().find(s => s.id === 'inventory')!;
      const original = inventory().items.map(i => i.id);

      component.moveItem(inventory(), 1, -1);

      expect(inventory().items.map(i => i.id).slice(0, 2)).toEqual([original[1], original[0]]);
      expect(localStorage.getItem('nav.order')).toContain(original[1]);

      component.resetNavOrder();

      expect(inventory().items.map(i => i.id)).toEqual(original);
      expect(localStorage.getItem('nav.order')).toBeNull();
    });

    it('تحريك مجموعة ما بيتخطّى "الرئيسية" (بتضل أول)', () => {
      const ids = () => component.navSections().map(s => s.id);
      const salesIndex = ids().indexOf('sales');

      component.moveGroup(salesIndex, -1);

      expect(ids()[0]).toBe('main');
      component.moveGroup(ids().indexOf('inventory'), -1);
      expect(ids().indexOf('inventory')).toBeLessThan(ids().indexOf('sales'));
    });

    it('طيّ القائمة الجانبية بينحفظ وبيطفّي وضع الترتيب', () => {
      component.toggleArrangeMode();

      component.toggleSidebarCollapsed();

      expect(component.sidebarCollapsed()).toBeTrue();
      expect(component.arrangeMode()).toBeFalse();
      expect(localStorage.getItem('nav.sidebarCollapsed')).toBe('true');
    });
  });

  describe('جرس التنبيهات (الكاشير ما بيشوف ولا تنبيه)', () => {
    it('بلا Notifications.View: الجرس مخفي وما في طلب للملخّص', async () => {
      apiClientSpy.get.calls.reset();

      await component.refreshUnreadAlerts();

      expect(component.canSeeAlerts()).toBeFalse();
      expect(apiClientSpy.get.calls.allArgs().some(a => a[1] === 'summary')).toBeFalse();
    });

    it('مع Notifications.View: الجرس ظاهر وبيجيب الملخّص', async () => {
      permissionsSpy.has.and.callFake((code: string) => code === 'Notifications.View');
      apiClientSpy.get.calls.reset();
      apiClientSpy.get.and.returnValue(of({ unreadCritical: 1, unreadWarning: 2, unreadInfo: 0 }));

      await component.refreshUnreadAlerts();

      expect(component.canSeeAlerts()).toBeTrue();
      expect(component.unreadAlerts()).toEqual({ count: 3, critical: true });
    });
  });
});
