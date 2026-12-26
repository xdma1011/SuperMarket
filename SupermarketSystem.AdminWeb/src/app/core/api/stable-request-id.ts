/** GUID جديد. `crypto.randomUUID` مش موجودة لو اللوحة مفتوحة بـhttp من جهاز تاني (مش localhost)، فبنولّده بـgetRandomValues. */
export function newRequestId(): string {
  if (typeof crypto.randomUUID === 'function') return crypto.randomUUID();
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, b => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

/**
 * مفتاح عدم التكرار (clientRequestId) لعملية مصاري: نفس المحتوى = نفس المفتاح لحد ما تنجح.
 * لو النت انقطع بعد ما السيرفر حفظ والمستخدم كبس مرة تانية، السيرفر بيعرف إنها نفس العملية بدل ما يسجّلها مرتين.
 * محتوى تاني (مبلغ أو فاتورة تانية) = مفتاح جديد. نادي done() بعد النجاح.
 */
export class StableRequestId {
  private fingerprint: string | null = null;
  private id = '';

  for(content: unknown): string {
    const fingerprint = JSON.stringify(content);
    if (fingerprint !== this.fingerprint) {
      this.fingerprint = fingerprint;
      this.id = newRequestId();
    }
    return this.id;
  }

  done(): void {
    this.fingerprint = null;
  }
}
