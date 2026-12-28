import 'models.dart';

/// توحيد النص للبحث، من الجهتين: بلا تشكيل ولا همزات، أرقام عربية = إنجليزية، وحرف مكرّر = مرة ("حلييب" بتلاقي "حليب").
String foldForSearch(String s) => s
    .toLowerCase()
    .replaceAllMapped(RegExp('[٠-٩]'), (m) => '${m[0]!.codeUnitAt(0) - 0x660}')
    .replaceAll(RegExp('[\u064B-\u0652\u0640ء]'), '')
    .replaceAll(RegExp('[أإآٱ]'), 'ا')
    .replaceAll('ؤ', 'و')
    .replaceAll('ئ', 'ي')
    .replaceAll('ة', 'ه')
    .replaceAll('ى', 'ي')
    .replaceAll(RegExp(r'[\-_/(),،]'), ' ')
    .replaceAllMapped(RegExp(r'([^\d\s.])\1+'), (m) => m[1]!);

List<String> _wordsOf(String s) => foldForSearch(s).split(RegExp(r'\s+')).where((w) => w.isNotEmpty).toList();

/// بحث الكاشير عن مادة وهو عم يكتب: اسم، تصنيف، أو أول/آخر الباركود. الأسماء بتتوحّد مرة وحدة مع الكتالوج، مش مع كل حرف.
class ProductSearch {
  static const limit = 60;
  final List<({Product product, String name, List<String> words, List<String> category, List<String> barcodes})> _rows;
  ProductSearch(Iterable<Product> products)
      : _rows = [
          for (final p in products)
            if (p.available)
              (product: p, name: _wordsOf(p.name).join(' '), words: _wordsOf(p.name), category: _wordsOf(p.category), barcodes: [for (final u in p.units) ...u.barcodes])
        ];

  /// "ال" التعريف ما بتفرق. substring(1) = "اللبن" بعد دمج اللامين.
  static bool _starts(String word, String q) => word.startsWith(q) || (word.startsWith('ال') && (word.startsWith(q, 2) || word.startsWith(q, 1)));

  /// 0 = الكلمة ببداية كلمة بالاسم أو بالباركود، 1 = جوّا الاسم، 2 = بالتصنيف، null = مش موجودة.
  static int? _rank(({Product product, String name, List<String> words, List<String> category, List<String> barcodes}) r, String q) {
    if (r.words.any((w) => _starts(w, q))) return 0;
    if (RegExp(r'^\d+$').hasMatch(q) && r.barcodes.any((b) => b.startsWith(q) || (q.length >= 4 && b.endsWith(q)))) return 0;
    if (r.name.contains(q)) return 1;
    return r.category.any((w) => _starts(w, q)) ? 2 : null;
  }

  /// الترتيب: اسمه بيبدأ باللي انكتب، بعدين بداية كلمة، بعدين جوّا الاسم، بعدين التصنيف. وبنفس الدرجة: الأكثر بيعًا على هالجهاز.
  ({List<Product> items, bool more}) find(String text, Map<String, int> sold) {
    final words = _wordsOf(text), whole = words.join(' ');
    if (words.isEmpty) return (items: const [], more: false);
    final hits = <(int, int, int, Product)>[];
    for (final (i, r) in _rows.indexed) {
      var worst = 0;
      for (final w in words) {
        final rank = _rank(r, w) ?? (w.length > 4 && w.startsWith('ال') ? _rank(r, w.substring(2)) : null);
        if (rank == null) {
          worst = -1;
          break;
        }
        if (rank > worst) worst = rank;
      }
      if (worst >= 0) hits.add((_starts(r.name, whole) ? 0 : worst + 1, -(sold[r.product.id] ?? 0), i, r.product));
    }
    hits.sort((a, b) => a.$1 != b.$1 ? a.$1 - b.$1 : (a.$2 != b.$2 ? a.$2 - b.$2 : a.$3 - b.$3));
    return (items: [for (final h in hits.take(limit)) h.$4], more: hits.length > limit);
  }
}
