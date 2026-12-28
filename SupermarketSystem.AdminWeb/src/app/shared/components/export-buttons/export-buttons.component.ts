import { Component, Input, inject, signal } from '@angular/core';
import { buildReportHtml, printReport } from '../../../core/export/print-report';
import { ReportTable, exportFileName } from '../../../core/export/report-table';
import { downloadXlsx } from '../../../core/export/xlsx';
import { BusinessTimeService } from '../../../core/services/business-time.service';

/**
 * كبستين Excel وPDF لأي صفحة (28/12/2026). الصفحة بتعطي `build`: بيجيب **كل** الصفوف بنفس الفلتر الظاهر (مش الصفحة المعروضة بس)
 * وبيرجّع الجدول، أو نص بيبين للمستخدم لو ما في إشي ينصدّر.
 */
@Component({
  selector: 'app-export-buttons',
  standalone: true,
  template: `
    <button type="button" class="btn-outline" [disabled]="busy() !== null" (click)="run('excel')">{{ busy() === 'excel' ? 'جارٍ التجهيز…' : 'Excel' }}</button>
    <button type="button" class="btn-outline" [disabled]="busy() !== null" (click)="run('pdf')" title="بتفتح نافذة الطباعة: اختار «حفظ كـPDF» أو اطبع">{{ busy() === 'pdf' ? 'جارٍ التجهيز…' : 'PDF / طباعة' }}</button>
    @if (message()) { <span class="export-message" role="alert">{{ message() }}</span> }
  `,
  styles: [':host { display: inline-flex; flex-wrap: wrap; align-items: center; gap: 8px; } .export-message { color: var(--red, #b3261e); font-size: 13px; }']
})
export class ExportButtonsComponent {
  @Input({ required: true }) build!: () => Promise<ReportTable | string>;
  readonly busy = signal<'excel' | 'pdf' | null>(null);
  readonly message = signal<string | null>(null);
  private readonly businessTime = inject(BusinessTimeService);

  async run(format: 'excel' | 'pdf'): Promise<void> {
    if (this.busy()) return;
    this.busy.set(format);
    this.message.set(null);
    try {
      const table = await this.build();
      if (typeof table === 'string' || table.rows.length === 0) {
        this.message.set(typeof table === 'string' ? table : 'ما في بيانات للتصدير.');
        return;
      }
      table.details = [...table.details, `صدر: ${this.businessTime.formatDateTime(new Date()).replace(',', '')}`];
      const name = exportFileName(table.title, this.businessTime.localDate(), format === 'excel' ? 'xlsx' : 'pdf');
      if (format === 'excel') downloadXlsx(table, name);
      else printReport(buildReportHtml(table, storeName(), name.replace(/\.pdf$/, '')));
    } catch {
      this.message.set('تعذّر التصدير. جرّب مرة تانية.');
    } finally {
      this.busy.set(null);
    }
  }
}

function storeName(): string {
  try {
    return localStorage.getItem('store.name') ?? '';
  } catch {
    return '';
  }
}
