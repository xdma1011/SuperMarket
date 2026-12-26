import { CommonModule } from '@angular/common';
import { Component, ElementRef, HostListener, Input, OnDestroy, ViewChild, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { ApiClient } from '../../core/api/api-client.service';
import { ApiController } from '../../core/api/api-controller.enum';
import { isRequestCancelled, latestRequest } from '../../core/api/latest-request';
import { SearchOperation } from '../../core/api/operations';
import { PermissionsService } from '../../core/services/permissions.service';
import { normalizeArabic } from '../../shared/components/select-filter/select-filter.component';
import { NAV_GROUPS, NAV_ITEMS } from '../../shared/models/nav-item';

export interface SearchHit {
  type: string;
  typeLabel: string;
  id: string | null;
  title: string;
  subtitle: string | null;
  link: string;
  amount?: number | null;
  atUtc?: string | null;
}

const MIN_SERVER_LENGTH = 2;
const DEBOUNCE_MS = 300;

/**
 * خانة بحث بالشريط العلوي - مرتين (طلب صاحب المشروع 23/12/2026):
 *   - records: فهرس كل النظام - صفحات، تقارير، إعدادات، أصناف، زبائن، موردين، موظفين...
 *   - documents: الفواتير والمستندات لحالها - بيع، شراء، إرجاع، نقل، جرد، طلبات توصيل.
 * النتائج من سيرفر واحد (GET /search) وبيفلترها حسب الصلاحيات؛ الصفحات والتقارير محلية وفورية.
 */
@Component({
  selector: 'app-global-search',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './global-search.component.html',
  styleUrl: './global-search.component.css'
})
export class GlobalSearchComponent implements OnDestroy {
  private readonly apiClient = inject(ApiClient);
  private readonly permissions = inject(PermissionsService);
  private readonly router = inject(Router);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly request = latestRequest();
  private debounce: ReturnType<typeof setTimeout> | null = null;

  @Input() kind: 'records' | 'documents' = 'records';
  /** حرف الاختصار مع Ctrl. */
  @Input() shortcut = 'k';
  @ViewChild('input') private input?: ElementRef<HTMLInputElement>;

  readonly query = signal('');
  readonly open = signal(false);
  readonly searching = signal(false);
  readonly failed = signal(false);
  readonly localHits = signal<SearchHit[]>([]);
  readonly serverHits = signal<SearchHit[]>([]);
  readonly hits = computed(() => [...this.localHits(), ...this.serverHits()]);
  readonly active = signal(0);

  get placeholder(): string {
    return this.kind === 'documents' ? 'فاتورة، مستند، رقم…' : 'ابحث بكل النظام…';
  }

  get label(): string {
    return this.kind === 'documents' ? 'بحث الفواتير والمستندات' : 'بحث بكل النظام';
  }

  ngOnDestroy(): void {
    if (this.debounce) clearTimeout(this.debounce);
  }

  onInput(value: string): void {
    this.query.set(value);
    if (this.debounce) clearTimeout(this.debounce);
    this.request.cancel();
    this.serverHits.set([]);
    this.failed.set(false);
    this.active.set(0);
    const text = value.trim();
    void this.updateLocalHits(text);
    const askServer = text.length >= MIN_SERVER_LENGTH;
    this.searching.set(askServer);
    this.open.set(text.length > 0);
    if (askServer) this.debounce = setTimeout(() => void this.search(text), DEBOUNCE_MS);
  }

  private async search(text: string): Promise<void> {
    try {
      const response = await this.request.run(this.apiClient.get<{ hits: SearchHit[] }>(
        ApiController.Search, SearchOperation.Search, undefined, { q: text, documents: this.kind === 'documents' }));
      this.serverHits.set(response?.hits ?? []);
    } catch (err) {
      if (isRequestCancelled(err)) return;
      this.failed.set(true);
    }
    this.searching.set(false);
  }

  /** الصفحات والتقارير: بلا سيرفر، من أول حرف. */
  private async updateLocalHits(text: string): Promise<void> {
    const wanted = normalizeArabic(text);
    if (this.kind === 'documents' || !wanted) {
      this.localHits.set([]);
      return;
    }
    const pages = NAV_ITEMS
      .filter(item => (!item.requiredPermission || this.permissions.has(item.requiredPermission)) && normalizeArabic(item.label).includes(wanted))
      .slice(0, 6)
      .map(item => ({
        type: 'page', typeLabel: 'صفحة', id: item.id, title: item.label,
        subtitle: NAV_GROUPS.find(g => g.id === item.group)?.label ?? null, link: item.route
      }));
    this.localHits.set(pages);
    if (!this.permissions.has('Reports.View')) return;

    // إعدادات التقارير بتتحمّل أول بحث بس - ما بتكبّر أول فتحة للوحة.
    const { buildReportNav } = await import('../../features/reports/report-configs');
    if (normalizeArabic(this.query().trim()) !== wanted) return;
    const reports = buildReportNav().flatMap(group => group.items.map(item => ({ ...item, group: group.title })))
      .filter(item => normalizeArabic(item.title).includes(wanted)).slice(0, 6)
      .map(item => ({
        type: 'report', typeLabel: 'تقرير', id: item.id, title: item.title, subtitle: item.group, link: `/reports?report=${item.id}`
      }));
    this.localHits.set([...pages, ...reports]);
  }

  move(event: Event, delta: number): void {
    event.preventDefault();
    const count = this.hits().length;
    if (count === 0) return;
    this.active.set((this.active() + delta + count) % count);
    setTimeout(() => this.host.nativeElement.querySelector('.hit.active')?.scrollIntoView({ block: 'nearest' }));
  }

  goToActive(): void {
    const hit = this.hits()[this.active()];
    if (hit) this.go(hit);
  }

  go(hit: SearchHit): void {
    void this.router.navigateByUrl(hit.link);
    this.clear();
    this.input?.nativeElement.blur();
  }

  clear(): void {
    this.onInput('');
  }

  @HostListener('document:keydown', ['$event'])
  onShortcut(event: KeyboardEvent): void {
    // code مش key: لوحة المفاتيح العربية بتعطي "ن" بدل "k".
    if ((event.ctrlKey || event.metaKey) && !event.altKey && !event.shiftKey && event.code === `Key${this.shortcut.toUpperCase()}`) {
      event.preventDefault();
      this.input?.nativeElement.focus();
      this.input?.nativeElement.select();
    }
  }

  @HostListener('document:click', ['$event'])
  onDocumentClick(event: Event): void {
    if (!this.host.nativeElement.contains(event.target as Node)) this.open.set(false);
  }
}
