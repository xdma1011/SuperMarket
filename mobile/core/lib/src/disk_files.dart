/// المتصفح: ما في ملفات (تخزين المتصفح نفسه ذرّي لكل مفتاح).
class DiskFiles {
  static DiskFiles? open() => null;
  Future<String?> read(String key) => throw UnsupportedError('');
  Future<void> write(String key, String value) => throw UnsupportedError('');
  Future<void> remove(String key) => throw UnsupportedError('');
  Future<List<String>> keys() => throw UnsupportedError('');
}
