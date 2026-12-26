export type ExportColumnType = 'text' | 'number' | 'currency' | 'percent';

export interface ReportTable {
  title: string;
  /** أسطر فوق الجدول: الفترة، الفرع، وقت الإصدار. */
  details: string[];
  /** المجاميع اللي بتبين كبطاقات بالصفحة. */
  totals: { label: string; value: number; type: ExportColumnType }[];
  columns: { label: string; type: ExportColumnType }[];
  rows: (string | number | null)[][];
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
