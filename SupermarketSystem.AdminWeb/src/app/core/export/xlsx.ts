import { ExportColumnType, ReportTable, totalRow } from './report-table';

/**
 * ملف Excel حقيقي (.xlsx) بلا مكتبة: ملف zip بلا ضغط فيه XML. الأرقام أرقام (بتنجمع وبتنفرز) مش نص، والورقة من اليمين لليسار.
 */
const encoder = new TextEncoder();

// بالـstyles.xml تحت: 0 عادي، 1 عنوان، 2 رأس جدول، 3 مبلغ، 4 عدد، 5 نسبة، 6 نص، 7 تفاصيل، 8 عدد صحيح (بلا نقطة زايدة: "24.").
const STYLE: Record<ExportColumnType, number> = { currency: 3, number: 4, percent: 5, text: 6 };

/** بترتيب الأنماط 3-6: مبلغ، عدد، نسبة، نص. */
const NUMBER_FORMATS = [164, 165, 166, 49];
/** نفس الأنماط 3-8 بحدود (خلايا الجدول)، وبعدها عريض وملوّن (المجموع). */
const BORDERED = 6;
const STRONG = 12;

const STYLES_XML = `<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
<numFmts count="3"><numFmt numFmtId="164" formatCode="#,##0.000"/><numFmt numFmtId="165" formatCode="#,##0.###"/><numFmt numFmtId="166" formatCode="0.0&quot;%&quot;"/></numFmts>
<fonts count="5"><font><sz val="11"/><name val="Arial"/></font><font><b/><sz val="15"/><name val="Arial"/></font><font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Arial"/></font><font><sz val="10"/><color rgb="FF6B5B50"/><name val="Arial"/></font><font><b/><sz val="11"/><name val="Arial"/></font></fonts>
<fills count="4"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FFB14A22"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFF6EAE2"/></patternFill></fill></fills>
<borders count="2"><border/><border><left style="thin"><color rgb="FFDDD0C5"/></left><right style="thin"><color rgb="FFDDD0C5"/></right><top style="thin"><color rgb="FFDDD0C5"/></top><bottom style="thin"><color rgb="FFDDD0C5"/></bottom></border></borders>
<cellStyleXfs count="1"><xf/></cellStyleXfs>
<cellXfs count="21"><xf/><xf fontId="1" applyFont="1"/><xf fontId="2" fillId="2" borderId="1" applyFont="1" applyFill="1" applyBorder="1" applyAlignment="1"><alignment vertical="center" wrapText="1"/></xf>${NUMBER_FORMATS.map(f => `<xf numFmtId="${f}" applyNumberFormat="1"/>`).join('')}<xf fontId="3" applyFont="1"/><xf numFmtId="3" applyNumberFormat="1"/>${[...NUMBER_FORMATS, 0, 3].map(f => `<xf numFmtId="${f}" borderId="1" applyNumberFormat="1" applyBorder="1"/>`).join('')}${[...NUMBER_FORMATS, 0, 3].map(f => `<xf numFmtId="${f}" fontId="4" fillId="3" borderId="1" applyNumberFormat="1" applyFont="1" applyFill="1" applyBorder="1"/>`).join('')}</cellXfs>
</styleSheet>`;

function numberStyle(type: ExportColumnType, value: number): number {
  return type === 'number' && Number.isInteger(value) ? 8 : STYLE[type];
}

function escapeXml(value: string): string {
  return value
    // رموز تحكم ممنوعة بالـXML - وحدة منها بتخلي Excel يرفض الملف كله.
    // eslint-disable-next-line no-control-regex
    .replace(/[\u0000-\u0008\u000B\u000C\u000E-\u001F\uFFFE\uFFFF]/g, '')
    .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
}

export function columnName(index: number): string {
  let name = '';
  for (let n = index + 1; n > 0; n = Math.floor((n - 1) / 26)) name = String.fromCharCode(65 + ((n - 1) % 26)) + name;
  return name;
}

function cell(row: number, column: number, value: string | number | null, style: number): string {
  if (value === null || value === '') return '';
  const reference = `${columnName(column)}${row}`;
  return typeof value === 'number' && Number.isFinite(value)
    ? `<c r="${reference}" s="${style}"><v>${value}</v></c>`
    : `<c r="${reference}" s="${typeof value === 'number' ? 6 : style}" t="inlineStr"><is><t xml:space="preserve">${escapeXml(String(value))}</t></is></c>`;
}

/** سطر رأس الجدول: العنوان، التفاصيل، المجاميع، وسطر فاضي. */
const headerRowOf = (table: ReportTable) => 1 + table.details.length + table.totals.length + 2;

function sheetXml(table: ReportTable): string {
  const rows: string[] = [];
  let row = 0;
  const add = (cells: string) => rows.push(`<row r="${row}">${cells}</row>`);
  row++; add(cell(row, 0, table.title, 1));
  for (const detail of table.details) { row++; add(cell(row, 0, detail, 7)); }
  for (const total of table.totals) { row++; add(cell(row, 0, total.label, 6) + cell(row, 1, total.value, numberStyle(total.type, total.value))); }
  const headerRow = headerRowOf(table);
  row = headerRow;
  if (table.columns.length > 0) add(table.columns.map((c, i) => cell(row, i, c.label, 2)).join(''));
  const styleOf = (value: string | number | null, i: number) => typeof value === 'number' ? numberStyle(table.columns[i].type, value) : 6;
  table.rows.forEach((values, index) => {
    row++;
    const extra = table.strongRows?.includes(index) ? STRONG : BORDERED;
    add(values.map((value, i) => cell(row, i, value, styleOf(value, i) + extra) || `<c r="${columnName(i)}${row}" s="${6 + extra}"/>`).join(''));
  });
  const lastDataRow = row;
  const sums = totalRow(table);
  if (sums) {
    row++;
    // SUBTOTAL(109): المجموع بيمشي مع الفلتر - فلترت على كاشير، بيطلع مجموعه هو.
    add(sums.map((value, i) => {
      const reference = `${columnName(i)}${row}`;
      return typeof value === 'number'
        ? `<c r="${reference}" s="${STYLE[table.columns[i].type] + STRONG}"><f>SUBTOTAL(109,${columnName(i)}${headerRow + 1}:${columnName(i)}${lastDataRow})</f><v>${value}</v></c>`
        : cell(row, i, value, 6 + STRONG) || `<c r="${reference}" s="${6 + STRONG}"/>`;
    }).join(''));
  }

  const widths = (table.columns.length > 0 ? table.columns : [{ label: '' }, { label: '' }]).map((c, i) => {
    const longest = Math.max(c.label.length, 12, ...[...table.rows.slice(0, 500), totalRow(table) ?? []].map(r => typeof r[i] === 'number' ? (r[i] as number).toLocaleString('en-US', { minimumFractionDigits: 3 }).length : String(r[i] ?? '').length), i === 0 ? 24 : 0);
    return `<col min="${i + 1}" max="${i + 1}" width="${Math.min(longest + 3, 60)}" customWidth="1"/>`;
  }).join('');
  const last = `${columnName(Math.max(table.columns.length - 1, 0))}${lastDataRow}`;
  const filter = table.rows.length > 0 ? `<autoFilter ref="A${headerRow}:${last}"/>` : '';
  const pane = table.columns.length > 0
    ? `<pane ySplit="${headerRow}" topLeftCell="A${headerRow + 1}" activePane="bottomLeft" state="frozen"/>` : '';
  return `<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetPr><pageSetUpPr fitToPage="1"/></sheetPr><sheetViews><sheetView rightToLeft="1" workbookViewId="0">${pane}</sheetView></sheetViews><cols>${widths}</cols><sheetData>${rows.join('')}</sheetData>${filter}<pageMargins left="0.4" right="0.4" top="0.5" bottom="0.6" header="0.3" footer="0.3"/><pageSetup paperSize="9" orientation="${table.columns.length > 6 ? 'landscape' : 'portrait'}" fitToWidth="1" fitToHeight="0"/><headerFooter><oddFooter>&amp;C&amp;P / &amp;N</oddFooter></headerFooter></worksheet>`;
}

const CRC_TABLE = Uint32Array.from({ length: 256 }, (_, n) => {
  let c = n;
  for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
  return c >>> 0;
});

export function crc32(bytes: Uint8Array): number {
  let crc = 0xffffffff;
  for (const byte of bytes) crc = CRC_TABLE[(crc ^ byte) & 0xff] ^ (crc >>> 8);
  return (crc ^ 0xffffffff) >>> 0;
}

function zip(files: { name: string; content: string }[]): Uint8Array {
  const parts: Uint8Array[] = [];
  const directory: Uint8Array[] = [];
  let offset = 0;
  for (const file of files) {
    const name = encoder.encode(file.name);
    const data = encoder.encode(file.content);
    const common = (view: DataView, at: number) => {
      view.setUint16(at, 20, true); // النسخة المطلوبة
      view.setUint32(at + 6, 0x00210000, true); // 1980-01-01
      view.setUint32(at + 10, crc32(data), true);
      view.setUint32(at + 14, data.length, true);
      view.setUint32(at + 18, data.length, true);
      view.setUint16(at + 22, name.length, true);
    };
    const local = new Uint8Array(30 + name.length);
    const localView = new DataView(local.buffer);
    localView.setUint32(0, 0x04034b50, true);
    common(localView, 4);
    local.set(name, 30);

    const entry = new Uint8Array(46 + name.length);
    const entryView = new DataView(entry.buffer);
    entryView.setUint32(0, 0x02014b50, true);
    entryView.setUint16(4, 20, true);
    common(entryView, 6);
    entryView.setUint32(42, offset, true);
    entry.set(name, 46);

    parts.push(local, data);
    directory.push(entry);
    offset += local.length + data.length;
  }
  const directorySize = directory.reduce((sum, e) => sum + e.length, 0);
  const end = new Uint8Array(22);
  const endView = new DataView(end.buffer);
  endView.setUint32(0, 0x06054b50, true);
  endView.setUint16(8, files.length, true);
  endView.setUint16(10, files.length, true);
  endView.setUint32(12, directorySize, true);
  endView.setUint32(16, offset, true);

  const all = [...parts, ...directory, end];
  const result = new Uint8Array(all.reduce((sum, p) => sum + p.length, 0));
  let at = 0;
  for (const part of all) { result.set(part, at); at += part.length; }
  return result;
}

const XML = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n';
const PACKAGE = 'http://schemas.openxmlformats.org/package/2006';
const OFFICE = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships';
const SHEET = 'application/vnd.openxmlformats-officedocument.spreadsheetml';

export function buildXlsx(table: ReportTable): Uint8Array {
  // اسم الورقة: 31 حرف كحد أقصى وبلا []:*?/\
  const sheetName = escapeXml(table.title.replace(/[[\]:*?/\\']/g, ' ').slice(0, 31).trim() || 'تقرير');
  // رأس الجدول بيتكرر على كل صفحة مطبوعة.
  const header = headerRowOf(table);
  const titles = table.columns.length > 0
    ? `<definedNames><definedName name="_xlnm.Print_Titles" localSheetId="0">'${sheetName}'!$${header}:$${header}</definedName></definedNames>` : '';
  return zip([
    { name: '[Content_Types].xml', content: `${XML}<Types xmlns="${PACKAGE}/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="${SHEET}.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="${SHEET}.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="${SHEET}.styles+xml"/></Types>` },
    { name: '_rels/.rels', content: `${XML}<Relationships xmlns="${PACKAGE}/relationships"><Relationship Id="rId1" Type="${OFFICE}/officeDocument" Target="xl/workbook.xml"/></Relationships>` },
    { name: 'xl/workbook.xml', content: `${XML}<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="${OFFICE}"><sheets><sheet name="${sheetName}" sheetId="1" r:id="rId1"/></sheets>${titles}</workbook>` },
    { name: 'xl/_rels/workbook.xml.rels', content: `${XML}<Relationships xmlns="${PACKAGE}/relationships"><Relationship Id="rId1" Type="${OFFICE}/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="${OFFICE}/styles" Target="styles.xml"/></Relationships>` },
    { name: 'xl/styles.xml', content: STYLES_XML },
    { name: 'xl/worksheets/sheet1.xml', content: sheetXml(table) }
  ]);
}

export function downloadXlsx(table: ReportTable, fileName: string): void {
  const blob = new Blob([buildXlsx(table)], { type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' });
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
}
