import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { Router, RouterOutlet, RouterLink, RouterLinkActive, NavigationEnd } from '@angular/router';
import { filter, firstValueFrom } from 'rxjs';
import { ThemeService } from '../../core/theme/theme.service';
import { AuthService } from '../../core/services/auth.service';
import { PermissionsService } from '../../core/services/permissions.service';
import { ApiClient } from '../../core/api/api-client.service';
import { isRequestCancelled, latestRequest } from '../../core/api/latest-request';
import { ApiController } from '../../core/api/api-controller.enum';
import { focusSearchHit } from '../../core/services/search-navigation';
import { CashierSyncOperation, NotificationsOperation } from '../../core/api/operations';
import { NAV_GROUPS, NAV_ICONS, NAV_ITEMS, NavGroupId, NavItem } from '../../shared/models/nav-item';
import { GlobalSearchComponent } from '../global-search/global-search.component';

interface NavSection {
  id: NavGroupId;
  label: string | null;
  items: NavItem[];
}

const COLLAPSED_GROUPS_STORAGE_KEY = 'nav.collapsedGroups';
const SIDEBAR_COLLAPSED_STORAGE_KEY = 'nav.sidebarCollapsed';
const NAV_ORDER_STORAGE_KEY = 'nav.order';
/** آخر اسم محل معروف - صفحة الدخول بتقرأه (login.component.ts). */
export const STORE_NAME_STORAGE_KEY = 'store.name';

/** ترتيب شخصي للقائمة (لكل متصفح): ترتيب المجموعات، وترتيب الصفحات جوّا كل مجموعة. */
interface NavOrder {
  groups: NavGroupId[];
  items: Partial<Record<NavGroupId, string[]>>;
}

/** بترتّب حسب قائمة مفضّلة؛ اللي مش بالقائمة (صفحة جديدة مثلًا) بيضل بترتيبه الافتراضي بالآخر. */
function orderBy<T>(list: T[], key: (item: T) => string, preferred: string[] | undefined): T[] {
  if (!preferred?.length) {
    return list;
  }
  const rank = (item: T) => {
    const index = preferred.indexOf(key(item));
    return index < 0 ? preferred.length + list.indexOf(item) : index;
  };
  return [...list].sort((a, b) => rank(a) - rank(b));
}

@Component({
  selector: 'app-shell',
  standalone: true,
  imports: [CommonModule, GlobalSearchComponent, RouterOutlet, RouterLink, RouterLinkActive],
  templateUrl: './shell.component.html',
  styleUrl: './shell.component.css'
})
export class ShellComponent {
  // آخر طلب بس: تنقّل سريع بين الصفحات (عدّاد الجرس) ما بيخلّي رد قديم يغطّي الجديد
  private readonly alertsRequest = latestRequest();

  readonly navItems = computed(() =>
    NAV_ITEMS.filter(item => !item.requiredPermission || this.permissionsService.has(item.requiredPermission))
  );

  /** الجرس بس لمين عنده Notifications.View (الكاشير بلا تنبيهات - قرار صاحب المشروع 1/10/2026 "الكاشير ما يشوف اشي"). */
  readonly canSeeAlerts = computed(() => this.permissionsService.loaded() && this.permissionsService.has('Notifications.View'));

  /** ترتيب شخصي من المستخدم (زر "ترتيب القائمة")؛ null = الترتيب الافتراضي. */
  readonly navOrder = signal<NavOrder | null>(this.readNavOrder());

  /** المجموعات الظاهرة بس (مجموعة كل عناصرها مخفية بالصلاحيات ما بتطلع عنوانها فاضي)، بالترتيب الشخصي لو في. */
  readonly navSections = computed<NavSection[]>(() => {
    const visible = this.navItems();
    const order = this.navOrder();
    const groups = orderBy(NAV_GROUPS, g => g.id, order?.groups);
    return groups
      .map(g => ({
        id: g.id,
        label: g.label,
        items: orderBy(visible.filter(i => i.group === g.id), i => i.id, order?.items[g.id])
      }))
      .filter(section => section.items.length > 0);
  });

  /** وضع ترتيب القائمة: أسهم ↑↓ بدل الروابط، وزر إعادة الترتيب الافتراضي. */
  readonly arrangeMode = signal(false);

  /** القائمة الجانبية مطويّة لأيقونات بس (كمبيوتر) - تفضيل لكل متصفح. */
  readonly sidebarCollapsed = signal<boolean>(this.readFlag(SIDEBAR_COLLAPSED_STORAGE_KEY));

  readonly icons = NAV_ICONS;

  /** مفضّلة شخصية لكل متصفح - لو التخزين مش متاح بتفتح كل المجموعات عادي. */
  readonly collapsedGroups = signal<Set<NavGroupId>>(this.readCollapsedGroups());

  /** اسم المحل من الإعدادات (نفس اللي بينطبع على فاتورة الكاشير) - بدل اسم تجريبي ثابت. */
  readonly storeName = signal<string | null>(null);

  readonly userInitials = computed(() => {
    const name = (this.authService.currentUserFullName() ?? '').trim();
    if (!name) {
      return '؟';
    }
    // من الاسم الفعلي للمستخدم (كانت "م.س" ثابتة): أول حرفين من أول كلمتين، أو أول حرف لكلمة وحدة.
    const parts = name.split(/\s+/).filter(Boolean);
    return parts.length > 1 ? `${parts[0][0]}.${parts[1][0]}` : parts[0][0].toLocaleUpperCase();
  });

  readonly drawerOpen = signal(false);
  /** عدّاد الجرس: غير المقروء (عالية + متوسطة)؛ critical = في عالي الأولوية (الشارة بتصير حمرا). */
  readonly unreadAlerts = signal<{ count: number; critical: boolean }>({ count: 0, critical: false });
  private readonly destroyRef = inject(DestroyRef);

  constructor(
    readonly theme: ThemeService,
    readonly authService: AuthService,
    readonly permissionsService: PermissionsService,
    private readonly apiClient: ApiClient,
    private readonly router: Router
  ) {
    if (!this.permissionsService.loaded()) {
      this.permissionsService.load();
    }

    this.router.events.pipe(filter(e => e instanceof NavigationEnd)).subscribe(() => {
      this.drawerOpen.set(false);
      this.expandGroupOfCurrentRoute();
      this.scrollActiveItemIntoView();
      void this.refreshUnreadAlerts();
      const focus = this.router.parseUrl(this.router.url).queryParamMap.get('focus');
      if (focus) focusSearchHit(focus);
    });

    this.loadStoreName();
    void this.refreshUnreadAlerts();
    const pollHandle = setInterval(() => void this.refreshUnreadAlerts(), 60_000);
    this.destroyRef.onDestroy(() => clearInterval(pollHandle));
  }

  /** بلا صلاحية Notifications.View (403) أو خطأ شبكة = الجرس بلا عدّاد، بصمت. */
  async refreshUnreadAlerts(): Promise<void> {
    if (this.permissionsService.loaded() && !this.permissionsService.has('Notifications.View')) {
      this.unreadAlerts.set({ count: 0, critical: false });
      return;
    }
    try {
      const s = await this.alertsRequest.run(this.apiClient.get<{ unreadCritical: number; unreadWarning: number; unreadInfo: number }>(
        ApiController.Notifications, NotificationsOperation.Summary));
      this.unreadAlerts.set({ count: (s?.unreadCritical ?? 0) + (s?.unreadWarning ?? 0), critical: (s?.unreadCritical ?? 0) > 0 });
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.unreadAlerts.set({ count: 0, critical: false });
    }
  }

  isGroupCollapsed(groupId: NavGroupId): boolean {
    return this.collapsedGroups().has(groupId);
  }

  toggleGroup(groupId: NavGroupId): void {
    const next = new Set(this.collapsedGroups());
    if (next.has(groupId)) {
      next.delete(groupId);
    } else {
      next.add(groupId);
    }
    this.collapsedGroups.set(next);
    this.writeCollapsedGroups(next);
  }

  /** الصفحة المفتوحة لازم تبين بالقائمة حتى لو مكانها تحت (القائمة أطول من الشاشة). */
  private scrollActiveItemIntoView(): void {
    setTimeout(() => document.querySelector('.nav-list .nav-item.active')?.scrollIntoView({ block: 'nearest' }), 50);
  }

  /** الصفحة المفتوحة حاليًا ما بتضل مخبّاية جوّا مجموعة مطويّة. */
  private expandGroupOfCurrentRoute(): void {
    const path = this.router.url.split('?')[0];
    const active = NAV_ITEMS
      .filter(i => i.route === '/' ? path === '/' : path === i.route || path.startsWith(i.route + '/'))
      .sort((a, b) => b.route.length - a.route.length)[0];

    if (active && this.collapsedGroups().has(active.group)) {
      this.toggleGroup(active.group);
    }
  }

  private readCollapsedGroups(): Set<NavGroupId> {
    try {
      const raw = localStorage.getItem(COLLAPSED_GROUPS_STORAGE_KEY);
      return new Set(raw ? (JSON.parse(raw) as NavGroupId[]) : []);
    } catch {
      return new Set();
    }
  }

  private writeCollapsedGroups(groups: Set<NavGroupId>): void {
    try {
      localStorage.setItem(COLLAPSED_GROUPS_STORAGE_KEY, JSON.stringify([...groups]));
    } catch {
      /* تفضيل شكلي بس - فشل الحفظ ما بيأثر على شي. */
    }
  }

  private async loadStoreName(): Promise<void> {
    try {
      const branding = await firstValueFrom(
        this.apiClient.get<{ storeName: string | null }>(ApiController.CashierSync, CashierSyncOperation.StoreBranding)
      );
      this.storeName.set(branding?.storeName?.trim() || null);
      // صفحة الدخول بتعرضه المرة الجاية (بلا endpoint عام بلا دخول).
      try {
        if (branding?.storeName?.trim()) localStorage.setItem(STORE_NAME_STORAGE_KEY, branding.storeName.trim());
      } catch {
        /* تخزين المتصفح ممنوع - صفحة الدخول بتعرض الاسم العام. */
      }
    } catch {
      /* بلا صلاحية Sales.Create أو بلا اتصال - بيضل الاسم العام. */
    }
  }

  toggleDrawer(): void {
    this.drawerOpen.update(open => !open);
  }

  closeDrawer(): void {
    this.drawerOpen.set(false);
  }

  // === طيّ القائمة وترتيبها ===

  toggleSidebarCollapsed(): void {
    const next = !this.sidebarCollapsed();
    this.sidebarCollapsed.set(next);
    this.writeFlag(SIDEBAR_COLLAPSED_STORAGE_KEY, next);
    if (next) {
      this.arrangeMode.set(false);
    }
  }

  toggleArrangeMode(): void {
    this.arrangeMode.update(on => !on);
  }

  /** تحريك صفحة لفوق/لتحت جوّا مجموعتها. */
  moveItem(section: NavSection, index: number, delta: -1 | 1): void {
    const ids = section.items.map(i => i.id);
    const target = index + delta;
    if (target < 0 || target >= ids.length) {
      return;
    }
    [ids[index], ids[target]] = [ids[target], ids[index]];
    const current = this.currentOrder();
    this.saveNavOrder({ ...current, items: { ...current.items, [section.id]: ids } });
  }

  /** تحريك مجموعة كاملة لفوق/لتحت ("الرئيسية" بتضل أول دايمًا). */
  moveGroup(sectionIndex: number, delta: -1 | 1): void {
    const ids = this.navSections().map(s => s.id);
    const target = sectionIndex + delta;
    if (target < 0 || target >= ids.length || ids[target] === 'main' || ids[sectionIndex] === 'main') {
      return;
    }
    [ids[sectionIndex], ids[target]] = [ids[target], ids[sectionIndex]];
    this.saveNavOrder({ ...this.currentOrder(), groups: ids });
  }

  resetNavOrder(): void {
    this.navOrder.set(null);
    try {
      localStorage.removeItem(NAV_ORDER_STORAGE_KEY);
    } catch {
      /* تفضيل شكلي بس. */
    }
  }

  private currentOrder(): NavOrder {
    return this.navOrder() ?? { groups: this.navSections().map(s => s.id), items: {} };
  }

  private saveNavOrder(order: NavOrder): void {
    this.navOrder.set(order);
    try {
      localStorage.setItem(NAV_ORDER_STORAGE_KEY, JSON.stringify(order));
    } catch {
      /* تفضيل شكلي بس - فشل الحفظ ما بيأثر على شي. */
    }
  }

  private readNavOrder(): NavOrder | null {
    try {
      const raw = localStorage.getItem(NAV_ORDER_STORAGE_KEY);
      const parsed = raw ? (JSON.parse(raw) as NavOrder) : null;
      return parsed && Array.isArray(parsed.groups) && typeof parsed.items === 'object' ? parsed : null;
    } catch {
      return null;
    }
  }

  private readFlag(key: string): boolean {
    try {
      return localStorage.getItem(key) === 'true';
    } catch {
      return false;
    }
  }

  private writeFlag(key: string, value: boolean): void {
    try {
      localStorage.setItem(key, String(value));
    } catch {
      /* تفضيل شكلي بس. */
    }
  }

  get themeLabel(): string {
    return this.theme.mode() === 'dark' ? 'الوضع النهاري' : 'الوضع الليلي';
  }

  async logout(): Promise<void> {
    await this.authService.logout();
    this.permissionsService.reset();
    this.router.navigateByUrl('/login');
  }
}
