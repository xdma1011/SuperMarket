export type ExportColumnType = 'text' | 'number' | 'currency' | 'percent';

export interface ReportTable {
  title: string;
  /** أسطر فوق الجدول: الفترة، الفرع، وقت الإصدار. */
  details: string[];
  /** المجاميع اللي بتبين كبطاقات بالصفحة. */
  totals: { label: string; value: number; type: ExportColumnType }[];
  /** sum: عمود إله معنى ينجمع (مبلغ، مش سعر وحدة) - بيطلع سطر مجموع تحت الجدول. */
  columns: { label: string; type: ExportColumnType; sum?: boolean }[];
  rows: (string | number | null)[][];
  /** أرقام أسطر بتنكتب بخط عريض (نتائج كشف الربح). */
  strongRows?: number[];
}

/** سطر المجموع، أو null لو ما في عمود بينجمع. مقرّب للفلس: جمع الكسور العشرية بيطلّع 0.30000000000000004. */
export function totalRow(table: ReportTable): (string | number | null)[] | null {
  if (table.rows.length === 0 || !table.columns.some(c => c.sum)) return null;
  return table.columns.map((c, i) => c.sum
    ? Math.round(table.rows.reduce((sum, r) => sum + (typeof r[i] === 'number' ? (r[i] as number) : 0), 0) * 1000) / 1000
    : i === 0 ? 'المجموع' : null);
}

export function formatExportValue(value: string | number | null, type: ExportColumnType): string {
  if (value === null || value === '') return '—';
  if (type === 'text' || typeof value === 'string') return String(value);
  if (type === 'currency') return value.toLocaleString('en-US', { minimumFractionDigits: 3, maximumFractionDigits: 3 });
  if (type === 'percent') return `${value.toLocaleString('en-US', { minimumFractionDigits: 1, maximumFractionDigits: 1 })}%`;
  return value.toLocaleString('en-US', { maximumFractionDigits: 3 });
}

export function exportFileName(title: string, date: string, extension: string): string {
  return `${title.replace(/[\\/:*?"<>|]/g, ' ').trim()} ${date}.${extension}`;
}
