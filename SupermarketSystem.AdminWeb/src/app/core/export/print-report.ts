import { ReportTable, formatExportValue, totalRow } from './report-table';

const escapeHtml = (value: string) => value.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');

export function buildReportHtml(table: ReportTable, storeName: string, fileTitle: string): string {
  const totals = table.totals.map(t => `<div><span>${escapeHtml(t.label)}</span><b>${formatExportValue(t.value, t.type)}</b></div>`).join('');
  const head = table.columns.map(c => `<th>${escapeHtml(c.label)}</th>`).join('');
  const sums = totalRow(table);
  const rows = [...table.rows, ...(sums ? [sums] : [])].map((r, index) => `<tr${r === sums || table.strongRows?.includes(index) ? ' class="strong"' : ''}>${r.map((v, i) => {
    const type = table.columns[i].type;
    return `<td${type === 'text' ? '' : ' class="n"'}>${r === sums && v === null ? '' : escapeHtml(formatExportValue(v, type))}</td>`;
  }).join('')}</tr>`).join('');
  const landscape = table.columns.length > 6 ? ' landscape' : '';
  return `<!doctype html><html lang="ar" dir="rtl"><head><meta charset="utf-8"><title>${escapeHtml(fileTitle)}</title><style>
@page { size: A4${landscape}; margin: 12mm; }
body { margin: 0; font: 11px/1.5 Tajawal, Tahoma, Arial, sans-serif; color: #221a15; }
header { border-bottom: 2px solid #b14a22; padding-bottom: 8px; margin-bottom: 10px; }
h1 { margin: 0; font-size: 19px; } header p { margin: 2px 0 0; color: #6b5b50; }
.totals { display: flex; flex-wrap: wrap; gap: 8px; margin-bottom: 12px; }
.totals div { border: 1px solid #ddd0c5; border-radius: 6px; padding: 6px 12px; } .totals span { display: block; color: #6b5b50; font-size: 10px; } .totals b { font-size: 14px; }
table { width: 100%; border-collapse: collapse; } thead { display: table-header-group; } tr { break-inside: avoid; }
th { background: #b14a22; color: #fff; text-align: start; -webkit-print-color-adjust: exact; print-color-adjust: exact; } th, td { padding: 5px 7px; border-bottom: 1px solid #e6dcd3; }
tr.strong td { font-weight: 700; background: #f6eae2; -webkit-print-color-adjust: exact; print-color-adjust: exact; }
.n { font-variant-numeric: tabular-nums; direction: ltr; text-align: right; white-space: nowrap; }
</style></head><body><header><h1>${escapeHtml(table.title)}</h1><p>${escapeHtml([storeName, ...table.details].filter(Boolean).join(' · '))}</p></header>
${totals ? `<div class="totals">${totals}</div>` : ''}${head ? `<table><thead><tr>${head}</tr></thead><tbody>${rows}</tbody></table>` : ''}</body></html>`;
}

/** PDF من نافذة الطباعة ("حفظ كـPDF") - المتصفح نفسه بيرسم العربي صح، وبنفس الكبسة بينطبع ورق. */
export function printReport(html: string): void {
  const frame = document.createElement('iframe');
  frame.style.cssText = 'position:fixed;width:0;height:0;border:0;inset:auto 0 0 auto';
  frame.setAttribute('aria-hidden', 'true');
  const pageTitle = document.title;
  frame.onload = () => {
    const target = frame.contentWindow;
    if (!target) return;
    // اسم ملف الـPDF المقترح من عنوان الصفحة (كروم بياخده من الصفحة الأم).
    document.title = frame.contentDocument?.title || pageTitle;
    const finish = () => {
      document.title = pageTitle;
      setTimeout(() => frame.remove(), 1000);
    };
    target.addEventListener('afterprint', finish, { once: true });
    target.focus();
    target.print();
  };
  frame.srcdoc = html;
  document.body.appendChild(frame);
}
