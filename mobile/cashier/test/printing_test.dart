// الطباعة كاملة على طابعة شبكة وهمية: البايتات بتوصل فعلًا، وبترجع بتنقرا كصورة. حفظ عيّنة: RECEIPT_PNG=/path flutter test test/printing_test.dart
import 'dart:io';
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:spkt_core/spkt_core.dart';
import 'package:supermarket_cashier_mobile/src/models.dart';
import 'package:supermarket_cashier_mobile/src/printer.dart';
import 'package:supermarket_cashier_mobile/src/receipt.dart';

import 'fake_server.dart';

class _FakePrinter {
  final ServerSocket _server;
  final _jobs = <Future<Uint8List>>[];
  _FakePrinter._(this._server) {
    _server.listen((s) => _jobs.add(s.fold(BytesBuilder(), (b, d) => b..add(d)).then((b) => b.takeBytes())));
  }
  static Future<_FakePrinter> start() async => _FakePrinter._(await ServerSocket.bind(InternetAddress.loopbackIPv4, 0));
  int get port => _server.port;
  Future<List<Uint8List>> stop() async {
    await Future<void>.delayed(const Duration(milliseconds: 50));
    await _server.close();
    return Future.wait(_jobs);
  }
}

/// اللي بتفهمه الطابعة من البايتات: (عرض، صفوف نقط، فيه نبضة درج، انقص الورق بالآخر). أي أمر غريب = فشل.
({int width, List<List<bool>> rows, bool drawer, bool cut}) _read(Uint8List b) {
  var i = 0, width = 0, drawer = false, cut = false;
  final rows = <List<bool>>[];
  bool at(List<int> bytes) => i + bytes.length <= b.length && [for (final (n, v) in bytes.indexed) b[i + n] == v].every((x) => x);
  while (i < b.length) {
    expect(cut, isFalse, reason: 'ولا إشي بعد القص');
    if (at(const [0x1B, 0x40])) {
      expect(i, 0);
      i += 2;
    } else if (at(drawerPulse)) {
      drawer = true;
      i += 5;
    } else if (at(const [0x1D, 0x76, 0x30, 0])) {
      final rowBytes = b[i + 4] | b[i + 5] << 8, count = b[i + 6] | b[i + 7] << 8;
      width = rowBytes * 8;
      i += 8;
      for (var y = 0; y < count; y++, i += rowBytes) {
        rows.add([for (var x = 0; x < width; x++) b[i + (x >> 3)] & (0x80 >> (x & 7)) != 0]);
      }
    } else if (at(const [0x1B, 0x64])) {
      i += 3;
    } else if (at(const [0x1D, 0x56])) {
      cut = true;
      i += 3;
    } else {
      fail('أمر مش مفهوم عند $i: ${b.sublist(i, i + 4 > b.length ? b.length : i + 4)}');
    }
  }
  return (width: width, rows: rows, drawer: drawer, cut: cut);
}

CartLine _line(String id, String name, num price, String quantity, {List<dynamic> promotions = const [], String unit = 'حبة'}) {
  final p = Product.fromJson(product(id, name, price,
      units: [{'unitId': 'u$id', 'unitName': unit, 'conversionFactorToBase': 1, 'isBaseUnit': true, 'barcodes': <String>[]}], promotions: promotions));
  return CartLine(product: p, unit: p.units.first, quantity: Dec.parse(quantity), catalogVersion: 1, promotion: p.promotions.firstOrNull);
}

Receipt _receipt(List<CartLine> cart, {String? customer, Dec? received, Dec? debt, String payment = 'كاش'}) => Receipt(
    number: 'SI-001842', cashier: 'أحمد الخطيب', payment: payment, at: DateTime(2026, 12, 27, 18, 5), cart: cart, shop: 'سوبرماركت النور', customer: customer, received: received, debt: debt);

final _cart = [
  _line('1', 'حليب طازج كامل الدسم 1 لتر', 1.25, '3', promotions: [promotion('x', 3, 3)]),
  _line('2', 'خبز عربي', 0.4, '2', unit: 'ربطة'),
  _line('3', 'جبنة عكاوي بلدي', 6.5, '0.350', unit: 'كيلو'),
  _line('4', 'زيت زيتون بكر ممتاز عصرة أولى على البارد من جبال عجلون عبوة عائلية 5 لتر', 38.75, '1'),
];

void main() {
  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    final font = FontLoader('packages/spkt_core/NotoSansArabic')
      ..addFont(rootBundle.load('packages/spkt_core/assets/fonts/NotoSansArabic-Regular.ttf'))
      ..addFont(rootBundle.load('packages/spkt_core/assets/fonts/NotoSansArabic-Bold.ttf'));
    await font.load();
    // محرّك الاختبار ما بيشوف خطوط النظام: للعيّنة بس.
    final latin = File('/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf');
    if (latin.existsSync()) await (FontLoader('Segoe UI')..addFont(Future.value(ByteData.sublistView(latin.readAsBytesSync())))).load();
  });
  setUp(freshDevice);

  Future<({int width, List<List<bool>> rows, bool drawer, bool cut})> print(Receipt r, {int width = 576, bool drawerWired = false, bool openDrawer = false}) async {
    final fake = await _FakePrinter.start();
    final printer = ReceiptPrinter(DeviceStore());
    await printer.save(PrinterSettings(kind: PrinterKind.network, host: '127.0.0.1', port: fake.port, width: width, drawer: drawerWired));
    expect(await printer.print(r, openDrawer: openDrawer), isNull);
    return _read((await fake.stop()).single);
  }

  /// هامش أبيض عاليمين والشمال، وفيه حبر فعلي بنص الصفحة.
  void looksFine(({int width, List<List<bool>> rows, bool drawer, bool cut}) page, int width) {
    expect(page.width, width);
    expect(page.cut, isTrue);
    for (final row in page.rows) {
      expect(row.take(4).any((x) => x) || row.skip(width - 4).any((x) => x), isFalse, reason: 'نص مقصوص عالطرف');
    }
    final ink = page.rows.fold<int>(0, (n, r) => n + r.where((x) => x).length) / (page.rows.length * width);
    expect(ink, inInclusiveRange(.02, .3));
    expect(page.rows.last.any((x) => x), isFalse);
  }

  for (final width in const [576, 384]) {
    test('الصورة اللي وصلت للطابعة مطابقة للفاتورة - عرض $width', () async {
      final r = _receipt(_cart, received: Dec.parse('60'), customer: '0791234567');
      final page = await print(r, width: width);
      looksFine(page, width);
      final image = await drawReceipt(r, width);
      expect(page.rows, hasLength(image.height));
      final pixels = (await image.toByteData(format: ui.ImageByteFormat.rawRgba))!.buffer.asUint8List();
      for (final (x, y) in [for (var y = 0; y < image.height; y += 7) for (var x = 0; x < width; x += 5) (x, y)]) {
        final i = (y * width + x) * 4;
        expect(page.rows[y][x], pixels[i] + pixels[i + 1] + pixels[i + 2] < 450);
      }
    });
  }

  test('60 صنف وأسماء طويلة: كله بينطبع على دفعات', () async {
    final many = [for (var i = 0; i < 60; i++) _line('$i', i.isEven ? 'صنف $i' : 'صنف $i باسم طويل كتير كتير لازم يلف على سطرين وما ينقص من الطرف', 12345.678, '99.5')];
    final page = await print(_receipt(many), width: 384);
    looksFine(page, 384);
    expect(page.rows.length, greaterThan(60 * 50));
  });

  test('نبضة الدرج: بس لما الدرج موصول وانطلبت', () async {
    expect((await print(_receipt(_cart), drawerWired: true, openDrawer: true)).drawer, isTrue);
    expect((await print(_receipt(_cart), drawerWired: true)).drawer, isFalse);
    expect((await print(_receipt(_cart), openDrawer: true)).drawer, isFalse);
  });

  test('فتح الدرج لحاله بلا فاتورة: نبضة بس', () async {
    final fake = await _FakePrinter.start();
    final printer = ReceiptPrinter(DeviceStore());
    await printer.save(PrinterSettings(kind: PrinterKind.network, host: '127.0.0.1', port: fake.port, drawer: true));
    expect(await printer.openDrawer(), isNull);
    expect(await fake.stop(), [drawerPulse]);
  });

  test('طابعة مطفية = رسالة عربية بلا كراش، وبلا طابعة = بلا خطأ، والإعدادات بتنحفظ', () async {
    final fake = await _FakePrinter.start();
    final dead = fake.port;
    await fake.stop();
    final printer = ReceiptPrinter(DeviceStore());
    expect(await printer.print(_receipt(_cart)), isNull);
    await printer.save(PrinterSettings(kind: PrinterKind.network, host: '127.0.0.1', port: dead, width: 384, drawer: true));
    expect(await printer.print(_receipt(_cart)), contains('ما في رد من الطابعة'));
    expect(await printer.openDrawer(), contains('ما في رد من الطابعة'));
    expect(printer.last!.number, 'SI-001842', reason: 'بتضل محفوظة لإعادة الطباعة');
    final again = ReceiptPrinter(DeviceStore());
    await again.load();
    expect(again.settings.toJson(), printer.settings.toJson());
  });

  test('عيّنة PNG', () async {
    final path = Platform.environment['RECEIPT_PNG'];
    if (path == null) return;
    for (final (name, width, r) in [
      ('80', 576, _receipt(_cart, received: Dec.parse('60'), customer: '0791234567')),
      ('58', 384, _receipt(_cart, payment: 'بالدين - محمد العلي', debt: Dec.parse('24.825'), customer: 'محمد العلي')),
    ]) {
      final image = await drawReceipt(r, width);
      File('$path-$name.png').writeAsBytesSync((await image.toByteData(format: ui.ImageByteFormat.png))!.buffer.asUint8List());
    }
  });
}
