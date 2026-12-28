import 'dart:convert';

import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:flutter/widgets.dart';
import 'package:spkt_core/spkt_core.dart';
import 'package:supermarket_cashier_mobile/main.dart';
import 'package:supermarket_cashier_mobile/src/cashier_store.dart';
import 'package:supermarket_cashier_mobile/src/models.dart';
import 'package:supermarket_cashier_mobile/src/product_search.dart';

import 'fake_server.dart';

const _catalog = [
  ('شوكولاتة بالحليب', 'حلويات', '6251111110001'), ('بسكويت حليب', 'بسكويت', '6251111110002'), ('حليب المراعي 1 لتر', 'ألبان', '6251111110003'), //
  ('حليب نيدو 900غ', 'ألبان', '6251111110004'), ('لبنة حمودة', 'ألبان', '6251111110005'), ('جبنة بيضا', 'ألبان', '6251111110006'), //
  ('مؤونة زيتون', 'معلبات', '6251111110007'), ('شاي ١٠٠ ظرف', 'مشروبات', '6251111114321'), ('اللبن العربي', 'ألبان', '6251111110009'), ('Pepsi 330', 'مشروبات', '6251111110010'),
];
List<Map<String, dynamic>> _products() => [for (final (i, (n, c, b)) in _catalog.indexed) product('p$i', n, 1, category: c, barcode: b)];

void main() {
  final search = ProductSearch([for (final p in _products()) Product.fromJson(p)]);
  List<String> names(String q, [Map<String, int> sold = const {}]) => [for (final p in search.find(q, sold).items) p.name];

  test('الاسم: اللي بيبدأ بالكلمة أول، وبعدها الأكثر بيعًا', () {
    expect(names('حليب'), hasLength(4));
    expect(names('حليب').take(2), ['حليب المراعي 1 لتر', 'حليب نيدو 900غ']);
    expect(names('حليب', {'p3': 5, 'p0': 99}).first, 'حليب نيدو 900غ'); // الأكثر بيعًا ما بيسبق اللي اسمه بيبدأ بالكلمة
  });

  test('أخطاء الكتابة العادية', () {
    for (final (q, name) in const [('حلييب مراعي', 'حليب المراعي 1 لتر'), ('المراعي حليب', 'حليب المراعي 1 لتر'), ('جبنه بيضاء', 'جبنة بيضا'), ('مونة', 'مؤونة زيتون'), //
        ('شاي 100', 'شاي ١٠٠ ظرف'), ('شاي ١٠٠', 'شاي ١٠٠ ظرف'), ('لبن عربي', 'اللبن العربي'), ('PEPSI', 'Pepsi 330'), ('الزيتون', 'مؤونة زيتون')]) {
      expect(names(q).first, name, reason: q);
    }
    expect(names('سمك'), isEmpty);
    expect(names('  '), isEmpty);
  });

  test('الباركود من أوله أو آخر 4 أرقام، والتصنيف', () {
    expect(names('4321'), ['شاي ١٠٠ ظرف']);
    expect(names('321'), isEmpty); // 3 أرقام بالآخر = صدفة
    expect(names('62511111143'), ['شاي ١٠٠ ظرف']);
    expect(names('ألبان'), hasLength(5));
    expect(names('البان نيدو'), ['حليب نيدو 900غ']);
  });

  test('أكثر من 60 نتيجة: بنقول إن في غيرهم', () {
    final many = ProductSearch([for (var i = 0; i < 61; i++) Product.fromJson(product('$i', 'صنف $i', 1))]);
    expect(many.find('صنف', const {}).items, hasLength(60));
    expect(many.find('صنف', const {}).more, isTrue);
  });

  test('الأكثر بيعًا بينحفظ، وكتالوج نسخة قديمة بلا تصنيف بيشتغل وبينسحب من جديد', () async {
    freshDevice();
    final server = FakeServer()..products = _products();
    var store = CashierStore(await signedInClient(server.client));
    await store.start();
    await store.sync();
    final nido = store.search('نيدو').single;
    for (var i = 0; i < 3; i++) {
      await store.sell(lines: [store.newLine(nido, nido.units.first, Dec.one)!], method: store.paymentMethods.first, paid: Dec.one);
    }
    await store.sync();
    final saved = await store.disk.readJson('catalog');
    await store.disk.writeJson('catalog', {...saved, 'products': [for (final row in saved['products']) (row as List).sublist(0, row.length - 1)]});
    store.dispose();

    server.offline = true;
    store = CashierStore(await signedInClient(server.client));
    await store.start();
    expect(store.search('حليب').first.name, 'حليب نيدو 900غ');
    expect(store.search('ألبان'), isEmpty);
    server.offline = false;
    await store.sync();
    expect(store.search('ألبان'), hasLength(5));
    store.dispose();
  });

  testWidgets('Enter: نتيجة وحدة بتنضاف، كذا نتيجة لأ، وأرقام ناقصة لأ. والسطر المختار بيضل ظاهر', (t) async {
    freshDevice();
    t.view
      ..physicalSize = const Size(1366, 768)
      ..devicePixelRatio = 1;
    addTearDown(t.view.reset);
    final server = FakeServer()..products = [..._products(), for (var i = 0; i < 40; i++) product('x$i', 'عصير $i', 1)];
    await t.pumpWidget(CashierMobileApp(api: ApiClient(appType: 'Cashier', clientName: 'CashierMobile', httpClient: server.client)));
    for (var i = 0; i < 10; i++) {
      await t.pump(const Duration(milliseconds: 50));
    }
    Future<void> type(String q) async {
      await t.enterText(find.byKey(const Key('search')), q);
      await t.testTextInput.receiveAction(TextInputAction.search);
      await t.pump(const Duration(milliseconds: 100));
    }

    String cart() => jsonEncode([for (final w in t.widgetList<Text>(find.byType(Text))) w.data ?? '']);
    await type('حليب');
    expect(find.byKey(const Key('results')), findsOneWidget);
    await type('4321');
    expect(find.byKey(const Key('results')), findsOneWidget);
    await type('2*نيدو');
    expect(find.byKey(const Key('results')), findsNothing);
    expect(cart(), contains('2.000 د.أ'));

    await t.enterText(find.byKey(const Key('search')), 'عصير');
    await t.pump();
    for (var i = 0; i < 25; i++) {
      await t.sendKeyEvent(LogicalKeyboardKey.arrowDown);
      await t.pump();
    }
    expect(find.text('عصير 24').hitTestable(), findsOneWidget);
    await t.sendKeyEvent(LogicalKeyboardKey.arrowUp);
    await t.testTextInput.receiveAction(TextInputAction.search);
    await t.pump(const Duration(milliseconds: 100));
    expect(cart(), contains('عصير 23'));
    await t.pumpWidget(const SizedBox());
    await t.pump(const Duration(seconds: 30));
  });
}
