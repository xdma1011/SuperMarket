import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:spkt_core/spkt_core.dart';
import 'package:supermarket_cashier_mobile/src/cashier_store.dart';
import 'package:supermarket_cashier_mobile/src/models.dart';

import 'fake_server.dart';

Dec d(String s) => Dec.parse(s);

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  late FakeServer server;
  setUp(() {
    freshDevice();
    server = FakeServer();
  });

  Future<CashierStore> open({bool closeAtEnd = true}) async {
    final s = CashierStore(await signedInClient(server.client));
    if (closeAtEnd) addTearDown(s.dispose);
    await s.start();
    await s.sync();
    return s;
  }

  Future<bool> sell(CashierStore s, {String code = '1001', String quantity = '2'}) async {
    final (p, u) = s.findBarcode(code)!;
    final line = s.newLine(p, u, d(quantity))!;
    return (await s.sell(lines: [line], method: s.paymentMethods.first, paid: line.total)).sent;
  }

  test('البيعة بتنحفظ على الجهاز قبل ما تنبعت', () async {
    final s = await open();
    Future<List<String>>? onDisk;
    server.onRequest = (r) {
      if (r.url.path.endsWith('/sales')) onDisk = DeviceStore().keys('sale.');
    };
    expect(await sell(s), isTrue);
    expect(await onDisk, hasLength(1));
    expect(await DeviceStore().keys('sale.'), isEmpty);
    expect(server.sales.values.single['payments'][0]['amount'], 2.51);
    expect(server.sales.values.single['items'][0]['catalogVersion'], 1);
    expect(server.sales.values.single['items'][0].containsKey('unitPrice'), isFalse);
  });

  test('بلا نت: بتضل بالطابور، وبعد إعادة فتح التطبيق بتنبعت مرة وحدة', () async {
    final s = await open(closeAtEnd: false);
    server.offline = true;
    expect(await sell(s), isFalse);
    expect(await sell(s, code: '1002'), isFalse);
    s.dispose();

    final again = CashierStore(await signedInClient(server.client));
    addTearDown(again.dispose);
    await again.start();
    await again.sync();
    expect(again.pending, hasLength(2));
    expect(again.findBarcode('1001'), isNotNull, reason: 'الأصناف من الجهاز');
    server.offline = false;
    await again.sync();
    expect(again.pending, isEmpty);
    expect(server.sales, hasLength(2));
  });

  test('الرد ضاع بعد ما السيرفر سجّل: نفس المفتاح، بيعة وحدة', () async {
    final s = await open();
    server.dropReplies = true;
    expect(await sell(s), isFalse);
    server.dropReplies = false;
    await s.sendPending();
    expect(s.pending, isEmpty);
    expect(server.sales, hasLength(1));
    expect(server.salePosts, 2);
  });

  test('بيعة مرفوضة ما بتوقّف اللي وراها، وما بتنحذف إلا بعد البلاغ', () async {
    final s = await open();
    server.offline = true;
    await sell(s);
    await sell(s);
    server
      ..offline = false
      ..rejectSales.add(s.pending.first.id);
    await s.sendPending();
    expect(s.pending.single.rejected, isTrue);
    expect(s.pending.single.lastError, 'السيرفر رفض البيعة');
    await expectLater(s.discard(s.pending.single), throwsA(isA<ApiException>()));
    expect(s.pending, hasLength(1), reason: 'البلاغ ما وصل');
    server.extra['/cashier-sync/report-discarded'] = (_) => reply({'acknowledged': true});
    await s.discard(s.pending.single);
    expect(await DeviceStore().keys('sale.'), isEmpty);
  });

  test('خطأ تخزين بعد الحفظ: البيعة محسوبة، والإرسال بيرجع يشتغل', () async {
    final disk = _FailingDisk();
    final s = CashierStore(await signedInClient(server.client), disk: disk);
    addTearDown(s.dispose);
    await s.start();
    await s.sync();
    disk.failRemove = true;
    expect(await sell(s), isFalse, reason: 'ما بترمي خطأ');
    expect(server.sales, hasLength(1));
    disk.failRemove = false;
    await s.sendPending();
    expect(s.pending, isEmpty);
    expect(server.sales, hasLength(1));
    disk.failWrite = true;
    await expectLater(sell(s), throwsStateError, reason: 'ما انحفظت = السلة بتضل');
    expect(server.sales, hasLength(1));
  });

  test('سيرفر بطيء ما بيوقّف الدور أكتر من 5 ثواني', () async {
    final s = await open();
    server.delay = const Duration(seconds: 8);
    final watch = Stopwatch()..start();
    expect(await sell(s), isFalse);
    expect(watch.elapsed.inSeconds, lessThan(7));
    await s.sendPending();
    expect(s.pending, isEmpty);
    expect(server.sales, hasLength(1));
  });

  test('وقت البيعة من ساعة السيرفر مش من الجهاز، وما بيرجع لورا', () async {
    server.utcNow = DateTime.utc(2031, 5, 5, 8);
    final s = await open();
    await sell(s);
    final stamp = DateTime.parse(server.sales.values.single['occurredAtUtc']);
    expect(stamp.difference(server.utcNow).inSeconds.abs(), lessThan(5));
    expect(server.sales.values.single['occurredAtUtc'], endsWith('Z'));
    server.offline = true;
    await sell(s);
    expect(s.pending.single.soldAt.isBefore(stamp), isFalse);
  });

  test('أسعار تغيّرت بنص السحب: ما بينخلط سعر نسختين', () async {
    final s = await open();
    server
      ..version = 2
      ..products = [product('1', 'لبن', 5), product('2', 'جبنة', 6)];
    var once = true;
    server.onRequest = (r) {
      if (once && r.url.path.endsWith('catalog-page')) {
        once = false;
        server.version = 3;
        server.products = [product('1', 'لبن', 7), product('2', 'جبنة', 8)];
      }
    };
    await s.sync();
    expect(s.catalogVersion, 3);
    expect(s.products.first.price, d('7'));
  });

  test('السعر بيتجمّد بالسلة مع رقم نسخته', () async {
    final s = await open();
    final (p, u) = s.findBarcode('1001')!;
    final line = s.newLine(p, u, d('3'))!;
    server
      ..version = 2
      ..products = [product('1', 'لبن', 9)];
    await s.sync();
    expect(line.total, d('3.765'));
    expect(line.toJson()['catalogVersion'], 1);
    expect(s.findBarcode('1001')!.$1.price, d('9'));
  });

  test('توكن منتهي بيتجدد لحاله، والبيعة بتوصل', () async {
    final s = await open();
    server.expireToken = true;
    expect(await sell(s), isTrue);
    expect(server.refreshes, 1);
  });

  test('عرض الكمية على الكرتونة بالوحدة الأساسية، وأول عرض انعمل هو اللي بيمشي', () async {
    server.products = [
      product('1', 'مي', 0.5, units: [
        {'unitId': 'one', 'unitName': 'حبة', 'conversionFactorToBase': 1, 'isBaseUnit': true, 'barcodes': ['1']},
        {'unitId': 'box', 'unitName': 'كرتونة', 'conversionFactorToBase': 12, 'isBaseUnit': false, 'barcodes': ['12']},
      ], promotions: [
        promotion('new', 2, 0.1, created: '2026-06-01T00:00:00'),
        promotion('old', 3, 1),
        promotion('finished', 2, 0.1, created: '2025-01-01T00:00:00', end: '2026-02-01T00:00:00'),
      ])
    ];
    final s = await open();
    final (p, box) = s.findBarcode('12')!;
    final line = s.newLine(p, box, Dec.one)!;
    expect(line.total, d('4'));
    expect(line.toJson()['promotionId'], 'old');
    final two = s.newLine(p, p.units.first, d('2'))!;
    expect(two.total, d('1'));
    expect(two.toJson()['promotionId'], isNull, reason: 'ما كمّل حزمة');
  });

  test('صنف بدفعات: الأقرب انتهاء اللي بتكفي', () async {
    server.products = [
      product('1', 'حليب', 1, batchTracked: true, batches: [
        {'batchId': 'later', 'batchNumber': '2', 'expiryDate': '2027-05-01', 'quantityAvailable': 50},
        {'batchId': 'soon', 'batchNumber': '1', 'expiryDate': '2027-01-01', 'quantityAvailable': 3},
      ])
    ];
    final s = await open();
    final (p, u) = s.findBarcode('1001')!;
    expect(s.newLine(p, u, d('2'))!.batch!.id, 'soon');
    expect(s.newLine(p, u, d('10'))!.batch!.id, 'later');
    final over = s.newLine(p, u, d('99'))!;
    expect((over.batch!.id, over.overStock), ('soon', true));
  });

  test('10,000 صنف بيتخزّنوا وبيضل مكان للبيعات (حد المتصفح ~5 مليون حرف)', () async {
    String g(int i) => '3f2504e0-4f89-41d3-9a0c-${i.toRadixString(16).padLeft(12, '0')}';
    server.products = [
      for (var i = 0; i < 10000; i++)
        product(g(i), 'صنف طويل الاسم للتجربة رقم $i', 1.25, units: [
          {'unitId': g(i + 100000), 'unitName': 'حبة', 'conversionFactorToBase': 1.0, 'isBaseUnit': true, 'barcodes': ['62510000$i']}
        ])
    ];
    final s = await open();
    expect(s.products, hasLength(10000));
    final stored = jsonEncode(await DeviceStore().read('catalog')).length;
    expect(stored, lessThan(3000000));
    final watch = Stopwatch()..start();
    expect(s.search('الاسم 9999').single.name, endsWith('9999'));
    expect(watch.elapsedMilliseconds, lessThan(300));
  });

  test('الإرجاع: آخر حبة بتاخد كسر الفلس، ومجموع المرتجعات = صافي السطر', () {
    final net = d('10'), sold = d('3');
    var sum = Dec.zero;
    for (var i = 0; i < 3; i++) {
      sum += returnValue(net: net, sold: sold, returnedBefore: Dec.json(i), returning: Dec.one);
    }
    expect(sum, net);
    expect(splitRefund(d('7'), 'visa', [('cash', d('5')), ('visa', d('4'))]).map((r) => '${r.$1} ${r.$2}'), ['visa 4', 'cash 3']);
    expect(splitRefund(d('7'), 'visa', [('cash', d('9'))]).single.$1, 'visa', reason: 'السيرفر هو اللي بيحكم');
  });

  group('السلة المفتوحة وانقطاع الكهربا', () {
    HeldCart cart(CashierStore s, String id) {
      final (p, u) = s.findBarcode('1001')!;
      return HeldCart(id: id, at: s.now(), lines: [s.newLine(p, u, d('2'))!]);
    }

    test('قطعت بعد حفظ البيعة وقبل مسح السلة: ما بترجع وما بتنباع مرتين', () async {
      final a = await open(closeAtEnd: false);
      server.offline = true;
      await a.saveCart(cart(a, 'c1-000000000'));
      final snapshot = (await a.disk.read('cart'))!;
      await a.sell(lines: cart(a, 'c1-000000000').lines, method: a.paymentMethods.first, paid: d('2.51'), cartId: 'c1-000000000');
      a.dispose();
      await a.disk.write('cart', snapshot);
      server.offline = false;
      final b = await open();
      expect(b.takeRestoredCart(), isNull);
      expect(await b.disk.read('cart'), isNull);
      expect(server.sales.keys, ['c1-000000000']);
    });

    test('البيعة ما بتنبعت وسلتها لسا على الجهاز', () async {
      final a = await open();
      final disk = _StuckCart();
      final s = CashierStore(a.api, disk: disk);
      addTearDown(s.dispose);
      await s.start();
      await s.sync();
      await s.saveCart(cart(s, 'c1-000000000'));
      disk.stuck = true;
      await s.sell(lines: cart(s, 'c1-000000000').lines, method: s.paymentMethods.first, paid: d('2.51'), cartId: 'c1-000000000', onSaved: () => s.saveCart(null));
      expect(server.sales, isEmpty);
      expect(s.pending, hasLength(1), reason: 'محفوظة وبتستنى');
      disk.stuck = false;
      await s.sendPending();
      expect(server.sales.keys, ['c1-000000000']);
      expect(await disk.read('cart'), isNull);
    });

    test('قطعت بنص تعليق أو استرجاع: وحدة بس بتضل', () async {
      final a = await open();
      final c = cart(a, 'c1-000000000');
      await a.hold(c);
      await a.disk.writeJson('cart', c);
      final b = await open();
      expect(b.held, isEmpty);
      expect(b.takeRestoredCart()!.total, c.total);
    });

    test('سلة تالفة ما بتمنع الكاشير يفتح', () async {
      final a = await open();
      await a.disk.write('cart', '{"نص');
      final b = await open();
      expect(b.products, isNotEmpty);
      expect(b.takeRestoredCart(), isNull);
    });
  });

  test('جهة تانية جدّدت الجلسة بنفس اللحظة: ما بنطلّع المستخدم', () async {
    freshDevice();
    final server = FakeServer()
      ..expireToken = true
      ..rejectRefresh = true;
    final api = await signedInClient(server.client);
    final asked = api.get('/payment-methods');
    await Future<void>.delayed(const Duration(milliseconds: 100));
    await SessionStore().write({...session, 'accessToken': 'new', 'refreshToken': 'r9'});
    server.expireToken = false;
    expect(await asked, isNotEmpty);
    expect(api.session!.accessToken, 'new');
  });

  test('بيعة بلا نت بعد ما التلفون نام: وقتها الفعلي، والكمبيوتر ما بيتأثر بساعته', () async {
    for (final (platform, slept) in [(TargetPlatform.android, true), (TargetPlatform.windows, false)]) {
      debugDefaultTargetPlatformOverride = platform;
      addTearDown(() => debugDefaultTargetPlatformOverride = null);
      freshDevice();
      final server = FakeServer();
      var device = DateTime.utc(2020); // ساعة جهاز غلط أصلًا: المهم الفرق عنها
      final store = CashierStore(await signedInClient(server.client), deviceClock: () => device);
      await store.start();
      await store.sync();
      server.offline = true;
      device = device.add(const Duration(hours: 2)); // العدّاد (Stopwatch) ما تحرّك
      expect(store.now().difference(server.utcNow).inMinutes, slept ? 120 : 0);
      device = device.subtract(const Duration(hours: 5)); // حدا رجّع ساعة الجهاز: ما بنرجع لورا
      expect(store.now().isBefore(server.utcNow), isFalse);
      store.dispose();
    }
  });

  test('جرس الطلبات: بيرن للجديد، ونفس الطلب ما بيرن كل 20 ثانية، وبلا نت القائمة بتضل', () async {
    var orders = <dynamic>[], rings = 0;
    final server = FakeServer();
    freshDevice();
    server.extra['/orders'] = (_) => reply({'items': orders});
    final store = CashierStore(await signedInClient(server.client), ring: () async => rings++);
    await store.refreshOrders();
    expect(rings, 0);
    orders = [{'id': 'a', 'status': 1}, {'id': 'b', 'status': 2}];
    await store.refreshOrders();
    await store.refreshOrders();
    expect(rings, 1);
    orders = [...orders, {'id': 'c', 'status': 1}];
    await store.refreshOrders();
    expect((rings, store.newOrders.length), (2, 2));
    server.offline = true;
    await store.refreshOrders();
    expect((rings, store.orders.length), (2, 3));
    store.dispose();
  });
}

class _FailingDisk extends DeviceStore {
  bool failRemove = false, failWrite = false;
  @override
  Future<void> remove(String key) => failRemove ? throw StateError('disk') : super.remove(key);
  @override
  Future<void> write(String key, String value) => failWrite ? throw StateError('disk') : super.write(key, value);
}

/// قرص ما بيقدر يلمس ملف السلة.
class _StuckCart extends DeviceStore {
  bool stuck = false;
  @override
  Future<void> remove(String key) => stuck && key == 'cart' ? throw StateError('ممسوك') : super.remove(key);
  @override
  Future<void> write(String key, String value) => stuck && key == 'cart' ? throw StateError('ممسوك') : super.write(key, value);
}
