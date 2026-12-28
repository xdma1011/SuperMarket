import { buildReportHtml } from './print-report';
import { ReportTable, exportFileName, formatExportValue, totalRow } from './report-table';
import { buildXlsx, columnName, crc32 } from './xlsx';

describe('تصدير التقارير', () => {
  const table: ReportTable = {
    title: 'ديون الزبائن',
    details: ['الفرع: تجربة'],
    totals: [{ label: 'إجمالي الديون', value: 12.345, type: 'currency' }],
    columns: [{ label: 'الزبون', type: 'text' }, { label: 'الدين', type: 'currency' }, { label: 'الهاتف', type: 'text' }],
    rows: [['<أبو> & "شركاه"\u0001', 12.345, '0790000000'], ['=1+1', null, null]]
  };

  it('ملف zip سليم، والأرقام أرقام والهاتف نص بصفره', () => {
    const bytes = buildXlsx(table);
    const text = new TextDecoder().decode(bytes);
    expect(Array.from(bytes.slice(0, 4))).toEqual([0x50, 0x4b, 3, 4]);
    expect(text).toContain('<v>12.345</v>');
    expect(text).toContain('0790000000</t>');
    expect(text).toContain('&lt;أبو&gt; &amp; &quot;شركاه&quot;</t>');
    expect(text).toContain('rightToLeft="1"');
    // نص بيبدأ بـ= ما بينفّذ كمعادلة.
    expect(text).toContain('=1+1</t>');
    expect(text).not.toContain('<f>');
  });

  it('crc32 وأسماء الأعمدة', () => {
    expect(crc32(new TextEncoder().encode('123456789'))).toBe(0xcbf43926);
    expect([0, 25, 26, 701, 702].map(columnName)).toEqual(['A', 'Z', 'AA', 'ZZ', 'AAA']);
  });

  it('صفحة الطباعة: عربي من اليمين، بلا حقن HTML، والمبالغ 3 خانات', () => {
    const html = buildReportHtml(table, 'محل <تجربة>', 'ملف');
    expect(html).toContain('dir="rtl"');
    expect(html).toContain('محل &lt;تجربة&gt;');
    expect(html).toContain('12.345');
    expect(html).not.toContain('<أبو>');
    expect(formatExportValue(1234.5, 'currency')).toBe('1,234.500');
    expect(formatExportValue(null, 'currency')).toBe('—');
  });

  it('اسم الملف بلا رموز ممنوعة بويندوز', () => {
    expect(exportFileName('أ/ب: ج', '2026-12-23', 'xlsx')).toBe('أ ب  ج 2026-12-23.xlsx');
  });

  it('سطر المجموع: للأعمدة المعلَّمة بس، مقرّب للفلس، ومع الفلتر بـExcel', () => {
    const money: ReportTable = {
      title: 'ت', details: ['أ', 'ب'], totals: [],
      columns: [{ label: 'الاسم', type: 'text' }, { label: 'سعر الوحدة', type: 'currency' }, { label: 'القيمة', type: 'currency', sum: true }],
      rows: [['س', 1, 0.1], ['ص', 2, 0.2], ['ع', 3, null]]
    };
    expect(totalRow(money)).toEqual(['المجموع', null, 0.3]);
    expect(totalRow(table)).toBeNull();
    expect(totalRow({ ...money, rows: [] })).toBeNull();
    const text = new TextDecoder().decode(buildXlsx(money));
    // عنوان + سطرين تفاصيل + فاضي = الرأس بسطر 5، والبيانات 6-8.
    expect(text).toContain('<f>SUBTOTAL(109,C6:C8)</f><v>0.3</v>');
    expect(text).toContain('<autoFilter ref="A5:C8"/>');
    expect(text).toContain('!$5:$5</definedName>');
    expect(text).toContain('fitToWidth="1"');
    const html = buildReportHtml(money, '', 'ت');
    expect(html).toContain('class="strong"><td>المجموع</td><td class="n"></td><td class="n">0.300</td>');
  });
});
