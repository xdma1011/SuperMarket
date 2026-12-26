import { StableRequestId, newRequestId } from './stable-request-id';

describe('StableRequestId', () => {
  it('نفس المحتوى نفس المفتاح، ومحتوى تاني أو بعد النجاح مفتاح جديد', () => {
    const key = new StableRequestId();
    const first = key.for(['inv', 5]);
    expect(key.for(['inv', 5])).toBe(first);
    const second = key.for(['inv', 6]);
    expect(second).not.toBe(first);
    key.done();
    expect(key.for(['inv', 6])).not.toBe(second);
  });

  it('المفتاح GUID صحيح حتى لو randomUUID مش موجودة (لوحة مفتوحة بـhttp من جهاز تاني)', () => {
    const original = crypto.randomUUID;
    Object.defineProperty(crypto, 'randomUUID', { value: undefined, configurable: true });
    try {
      const id = newRequestId();
      expect(id).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
      expect(newRequestId()).not.toBe(id);
    } finally {
      Object.defineProperty(crypto, 'randomUUID', { value: original, configurable: true });
    }
  });
});
