import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:spkt_core/spkt_core.dart';
import 'package:supermarket_cashier_mobile/main.dart';

import 'fake_server.dart';

void main() {
  late FakeServer server;
  setUpAll(() async {
    for (final f in ['Regular', 'Bold']) {
      final loader = FontLoader('packages/spkt_core/NotoSansArabic')..addFont(rootBundle.load('packages/spkt_core/assets/fonts/NotoSansArabic-$f.ttf'));
      await loader.load();
    }
  });
  setUp(() {
    freshDevice();
    server = FakeServer()
      ..products = [
        product('1', 'لبن اسمه طويل كتير كتير لازم ما يخرب الشاشة على تلفون صغير', 1234.255, promotions: [promotion('x', 3, 2000)]),
        product('2', 'جبنة', 2.4),
      ];
  });

  Future<void> open(WidgetTester t, {Size size = const Size(360, 740), double text = 1}) async {
    t.view
      ..physicalSize = size
      ..devicePixelRatio = 1;
    t.platformDispatcher.textScaleFactorTestValue = text;
    addTearDown(t.view.reset);
    addTearDown(t.platformDispatcher.clearTextScaleFactorTestValue);
    await t.pumpWidget(CashierMobileApp(api: ApiClient(appType: 'Cashier', clientName: 'CashierMobile', httpClient: server.client)));
    for (var i = 0; i < 11; i++) {
      await t.pump(const Duration(milliseconds: 50));
    }
  }

  Future<void> scan(WidgetTester t, String code) async {
    await t.enterText(find.byKey(const Key('search')), code);
    await t.testTextInput.receiveAction(TextInputAction.search);
    await t.pump();
  }

  Future<void> close(WidgetTester t) async {
    await t.pumpWidget(const SizedBox());
    await t.pump(const Duration(seconds: 30));
  }

  for (final (size, text) in const [(Size(360, 740), 1.0), (Size(360, 740), 1.3), (Size(800, 1280), 1.0), (Size(1366, 768), 1.0)]) {
    testWidgets('بيع كامل ${size.width.toInt()} خط $text', (t) async {
      await open(t, size: size, text: text);
      await scan(t, '3*1001');
      expect(find.text('2,000.000 د.أ'), findsOneWidget);
      await scan(t, '1002');
      expect(find.text('2,002.400 د.أ'), findsOneWidget);
      await t.enterText(find.byKey(const Key('received')), '2010');
      await t.pump();
      expect(find.text('7.600'), findsOneWidget);
      await t.tap(find.byKey(const Key('complete')));
      await t.pump(const Duration(milliseconds: 100));
      await t.pump(const Duration(milliseconds: 100));
      expect(server.sales.values.single['payments'][0]['amount'], 2002.4);
      expect(find.text('السلة فاضية'), findsOneWidget);
      for (final tab in ['إرجاع', 'بالانتظار', 'التقفيل']) {
        await t.tap(find.text(tab));
        await t.pump(const Duration(milliseconds: 400));
      }
      expect(t.takeException(), isNull);
      await close(t);
    });
  }

  testWidgets('مبلغ سريع: الباقي للزبون بيضل ظاهر بعد البيع لحد البيعة الجاية', (t) async {
    await open(t);
    await scan(t, '1002');
    await t.ensureVisible(find.byKey(const Key('quick-1')));
    await t.tap(find.byKey(const Key('quick-1')));
    await t.pump();
    expect(find.text('2.600'), findsOneWidget, reason: '5 − 2.400');
    await t.tap(find.byKey(const Key('complete')));
    await t.pump(const Duration(milliseconds: 200));
    await t.pump(const Duration(milliseconds: 200));
    expect(server.sales.values.single['payments'][0]['amount'], 2.4, reason: 'بينبعت مبلغ الفاتورة مش المستلم');
    expect(find.text('رجّع للزبون'), findsOneWidget);
    expect(find.text('2.600'), findsOneWidget);
    await scan(t, '1002');
    expect(find.text('رجّع للزبون'), findsNothing);
    await close(t);
  });

  testWidgets('كبس مبلغ كاش وبعدها دفع فيزا: ما بيطلع باقي للزبون', (t) async {
    await open(t);
    await scan(t, '1002');
    await t.ensureVisible(find.byKey(const Key('quick-1')));
    await t.tap(find.byKey(const Key('quick-1')));
    await t.pump();
    expect(find.text('2.600'), findsOneWidget);
    await t.ensureVisible(find.text('فيزا'));
    await t.tap(find.text('فيزا'));
    await t.pump();
    expect(find.text('2.600'), findsNothing);
    await t.ensureVisible(find.byKey(const Key('complete')));
    await t.tap(find.byKey(const Key('complete')));
    await t.pump(const Duration(milliseconds: 200));
    await t.pump(const Duration(milliseconds: 200));
    expect(server.sales.values.single['payments'][0]['amount'], 2.4);
    expect(find.text('رجّع للزبون'), findsNothing);
    await close(t);
  });

  testWidgets('الكيبورد مفتوح على تلفون صغير بخط كبير: بلا Overflow وزر البيع بينوصل', (t) async {
    await open(t, text: 1.3);
    await scan(t, '1002');
    t.view.viewInsets = const FakeViewPadding(bottom: 300);
    await t.enterText(find.byKey(const Key('received')), '5');
    await t.pump(const Duration(milliseconds: 300));
    expect(t.takeException(), isNull);
    await t.ensureVisible(find.byKey(const Key('complete')));
    await t.pump();
    await t.tap(find.byKey(const Key('complete')));
    await t.pump(const Duration(milliseconds: 200));
    await t.pump(const Duration(milliseconds: 200));
    expect(server.sales, hasLength(1));
    expect(find.text('رجّع للزبون'), findsOneWidget);
    expect(t.takeException(), isNull);
    await close(t);
  });

  Future<void> pressClose(WidgetTester t) async {
    await t.pump(const Duration(milliseconds: 400)); // حركة إظهار الخانة المركّز عليها
    await t.ensureVisible(find.byKey(const Key('close')));
    await t.pump();
    await t.tap(find.byKey(const Key('close')));
    await t.pump(const Duration(milliseconds: 100));
    await t.pump(const Duration(milliseconds: 400));
  }

  Future<void> count(WidgetTester t, Map<String, String> fields) async {
    for (final e in fields.entries) {
      await t.ensureVisible(find.byKey(Key(e.key)));
      await t.enterText(find.byKey(Key(e.key)), e.value);
    }
    await t.pump();
  }

  group('كاشير الكمبيوتر', () {
    const desk = Size(1366, 768);
    Future<void> settle(WidgetTester t) async {
      for (var i = 0; i < 8; i++) {
        await t.pump(const Duration(milliseconds: 60));
      }
    }

    Future<void> press(WidgetTester t, LogicalKeyboardKey key) async {
      await t.sendKeyEvent(key);
      await settle(t);
    }

    testWidgets('F8 بيعلّق، F9 بيرجّع نفس الأصناف بنفس السعر، F12 بيبيع', (t) async {
      await open(t, size: desk);
      await scan(t, '3*1001');
      await scan(t, '1002');
      await press(t, LogicalKeyboardKey.f8);
      expect(find.text('السلة فاضية'), findsOneWidget);
      expect(find.text('المعلّقة (1)'), findsOneWidget);
      expect(server.sales, isEmpty, reason: 'التعليق مش بيع');
      // سعر جديد نزل وهي معلّقة: بترجع بسعرها ونسختها القديمة.
      server.version = 2;
      server.products[1] = product('2', 'جبنة', 9.9);
      await t.tap(find.text('مزامنة'));
      await settle(t);
      await press(t, LogicalKeyboardKey.f9);
      await t.tap(find.byKey(const Key('held-0')));
      await settle(t);
      expect(find.text('2,002.400 د.أ'), findsOneWidget);
      expect(await DeviceStore().keys('held.'), isEmpty);
      await press(t, LogicalKeyboardKey.f12);
      final items = server.sales.values.single['items'] as List;
      expect(items.map((i) => i['catalogVersion']), everyElement(1));
      expect(items.first['promotionId'], 'x');
      expect(t.takeException(), isNull);
      await close(t);
    });

    List<dynamic> reports() => [for (final b in server.bodies['/cashier-sync/held-carts'] ?? const []) (b['outcome'], b['total'], b['soldTotal'], b['note'])];
    Future<void> resume(WidgetTester t, [int i = 0]) async {
      await press(t, LogicalKeyboardKey.f9);
      await t.tap(find.byKey(Key('held-$i')));
      await settle(t);
    }

    Future<void> scanAndHold(WidgetTester t, String code) async {
      await scan(t, code);
      await press(t, LogicalKeyboardKey.f8);
    }

    testWidgets('معلّقة: الملاحظة بتضل، والحذف أو التفريغ أو البيع بأقل بيوصل للسيرفر، والبيع الكامل لأ', (t) async {
      server.extra['/cashier-sync/held-carts'] = (_) => reply({'wasReplay': false});
      await open(t, size: desk);
      await scanAndHold(t, '3*1002'); // 7.200
      await t.tap(find.byKey(const Key('labelHeld')));
      await settle(t);
      await t.enterText(find.byKey(const Key('heldLabel')), 'أبو أحمد');
      await t.tap(find.byKey(const Key('saveLabel')));
      await settle(t);
      // رجعت وانباعت كاملة: ولا بلاغ.
      await press(t, LogicalKeyboardKey.f9);
      expect(find.textContaining('أبو أحمد'), findsOneWidget);
      await t.tap(find.byKey(const Key('held-0')));
      await settle(t);
      await press(t, LogicalKeyboardKey.f12);
      expect(server.sales, hasLength(1));
      expect(reports(), isEmpty);

      // انحذفت من القائمة.
      await scanAndHold(t, '3*1002');
      await press(t, LogicalKeyboardKey.f9);
      await t.tap(find.byKey(const Key('delete-0')));
      await settle(t);
      await t.tap(find.text('احذف'));
      await settle(t);
      await t.tap(find.byTooltip('إغلاق'));
      await settle(t);
      expect(reports(), [('Discarded', 7.2, null, null)]);
      expect(server.bodies['/cashier-sync/held-carts']!.last['items'], 'جبنة ×3');

      // رجّعها ونقّصها وعلّقها مرة تانية وباعها: المقارنة مع اللي كان أول مرة.
      await scanAndHold(t, '3*1002');
      await resume(t);
      await press(t, LogicalKeyboardKey.numpadSubtract);
      await press(t, LogicalKeyboardKey.f8);
      await resume(t);
      await press(t, LogicalKeyboardKey.f12);
      expect(server.sales, hasLength(2));
      expect(reports().last, ('SoldForLess', 7.2, 4.8, null));

      // رجّعها وشال أصنافها وحدة وحدة، أو فرّغها بـEsc.
      await scanAndHold(t, '1002');
      await resume(t);
      await press(t, LogicalKeyboardKey.delete);
      await scanAndHold(t, '2*1002');
      await resume(t);
      await press(t, LogicalKeyboardKey.escape);
      await t.tap(find.text('فرّغها'));
      await settle(t);
      expect(reports().skip(2), [('Discarded', 2.4, null, null), ('Discarded', 4.8, null, null)]);
      final ids = [for (final b in server.bodies['/cashier-sync/held-carts']!) b['cartId']];
      expect(ids.toSet(), hasLength(4));

      // سلة عادية ما انعلّقت: تفريغها مش بلاغ.
      await scan(t, '1002');
      await press(t, LogicalKeyboardKey.delete);
      expect(reports(), hasLength(4));
      expect(t.takeException(), isNull);
      await close(t);
    });

    testWidgets('بلا نت: البلاغ بيستنى على الجهاز، واللي ضل معلّق بيوصل قبل التقفيل', (t) async {
      server.extra['/cashier-sync/held-carts'] = (_) => reply({'wasReplay': false});
      server.extra['/cash-closings'] = (_) => reply({'countedCash': 5});
      await open(t, size: desk);
      await scanAndHold(t, '1002');
      await scanAndHold(t, '1001');
      server.offline = true;
      await press(t, LogicalKeyboardKey.f9);
      await t.tap(find.byKey(const Key('delete-0')));
      await settle(t);
      await t.tap(find.text('احذف'));
      await settle(t);
      await t.tap(find.byTooltip('إغلاق'));
      await settle(t);
      expect(await DeviceStore().keys('cartReport.'), hasLength(1));
      expect(reports(), isEmpty);
      server.offline = false;
      await t.tap(find.text('التقفيل'));
      await settle(t);
      await count(t, {'coins': '5'});
      await pressClose(t);
      expect(find.text('فيه فواتير معلّقة'), findsOneWidget);
      await t.tap(find.byKey(const Key('dialogYes')));
      await settle(t);
      expect(reports().map((r) => r.$1).toSet(), {'Discarded', 'LeftAtClosing'});
      expect(server.bodies['/cash-closings'], hasLength(1));
      expect(await DeviceStore().keys('cartReport.'), isEmpty);
      expect(await DeviceStore().keys('held.'), hasLength(1), reason: 'التقفيل ما بيمحي المعلّقة');
      await close(t);
    });

    testWidgets('المعلّقة بتضل بعد إغلاق التطبيق، وسلة مفتوحة ما بتضيع لما ترجع غيرها', (t) async {
      await open(t, size: desk);
      await scan(t, '1002');
      await press(t, LogicalKeyboardKey.f8);
      await close(t);
      await open(t, size: desk);
      await scan(t, '2*1002');
      await press(t, LogicalKeyboardKey.f9);
      await t.tap(find.byKey(const Key('held-0')));
      await settle(t);
      expect(find.text('2.400 د.أ'), findsOneWidget);
      expect(find.text('المعلّقة (1)'), findsOneWidget, reason: 'السلة اللي كانت مفتوحة انعلّقت لحالها');
      await close(t);
    });

    testWidgets('انقطاع كهربا بنص السلة: بترجع نفسها، وبعد البيع ما بترجع', (t) async {
      await open(t, size: desk);
      await scan(t, '3*1001');
      await scan(t, '1002');
      await press(t, LogicalKeyboardKey.numpadAdd);
      await t.pump(const Duration(milliseconds: 50));
      final disk = DeviceStore(), cut = (await disk.read('cart'))!;
      await close(t);
      // الكهربا ما بتستنى التعليق اللي بيصير عند الإغلاق العادي: بنرجّع القرص زي لحظة الانقطاع.
      for (final k in await disk.keys('held.')) {
        await disk.remove(k);
      }
      await disk.write('cart', cut);
      await open(t, size: desk);
      expect(find.text('2,004.800 د.أ'), findsOneWidget);
      expect(find.textContaining('رجعت السلة'), findsOneWidget);
      await press(t, LogicalKeyboardKey.f12);
      expect(server.sales, hasLength(1));
      expect(await disk.read('cart'), isNull);
      await close(t);
      await open(t, size: desk);
      expect(find.text('السلة فاضية'), findsOneWidget);
      await close(t);
    });

    testWidgets('سلة ممسوحة أو معلّقة ما بترجع لحالها', (t) async {
      await open(t, size: desk);
      await scan(t, '1002');
      await press(t, LogicalKeyboardKey.delete);
      expect(await DeviceStore().read('cart'), isNull);
      await scan(t, '1002');
      await press(t, LogicalKeyboardKey.f8);
      expect(await DeviceStore().read('cart'), isNull);
      await press(t, LogicalKeyboardKey.f9);
      await t.tap(find.byKey(const Key('held-0')));
      await settle(t);
      expect(await DeviceStore().read('cart'), isNotNull, reason: 'المسترجعة صارت مفتوحة ومحفوظة');
      expect(await DeviceStore().keys('held.'), isEmpty);
      await close(t);
    });

    testWidgets('انتهت الجلسة والسلة معبّاية: بتنحفظ بالمعلّقة', (t) async {
      await open(t, size: desk);
      await scan(t, '1002');
      server.expireToken = true;
      server.rejectRefresh = true;
      await t.tap(find.text('مزامنة'));
      await settle(t);
      await t.pump(const Duration(seconds: 1)); // بنستنى لو جهة تانية جدّدت الجلسة
      await settle(t);
      expect(find.byKey(const Key('username')), findsOneWidget);
      expect(await DeviceStore().keys('held.'), hasLength(1));
      await close(t);
    });

    testWidgets('قارئ الباركود والتركيز مش على الخانة: الصنف بينضاف وEnter ما بتكبس زر', (t) async {
      await open(t, size: desk);
      await scan(t, '1002');
      FocusManager.instance.primaryFocus?.unfocus();
      await t.pump();
      for (final k in [LogicalKeyboardKey.digit1, LogicalKeyboardKey.digit0, LogicalKeyboardKey.digit0, LogicalKeyboardKey.digit2, LogicalKeyboardKey.enter]) {
        await t.sendKeyEvent(k);
      }
      await settle(t);
      expect(find.text('4.800 د.أ'), findsOneWidget, reason: 'حبتين');
      expect(server.sales, isEmpty);
      await close(t);
    });

    testWidgets('سيرفر بطيء: الزبون الجاي بيبلّش فورًا، والبيعتين بيوصلوا مرة وحدة', (t) async {
      await open(t, size: desk);
      await scan(t, '1001');
      server.delay = const Duration(seconds: 3);
      await press(t, LogicalKeyboardKey.f12);
      await scan(t, '1002');
      expect(find.text('2.400 د.أ'), findsOneWidget, reason: 'المسحة ما ضاعت والسيرفر لسا ما ردّ');
      await press(t, LogicalKeyboardKey.f12);
      for (var i = 0; i < 11; i++) {
        await t.pump(const Duration(seconds: 1));
      }
      expect(server.sales, hasLength(2));
      expect(server.salePosts, 2);
      await close(t);
    });

    testWidgets('باركود مش معروف ما بيخرّب المسحات اللي بعده', (t) async {
      await open(t, size: desk);
      await scan(t, '99999');
      await settle(t);
      final field = t.widget<TextField>(find.byKey(const Key('search'))).controller!;
      expect(field.selection, const TextSelection(baseOffset: 0, extentOffset: 5), reason: 'أول حرف جاي بيستبدله');
      FocusManager.instance.primaryFocus?.unfocus();
      field.selection = const TextSelection(baseOffset: 0, extentOffset: 5);
      await t.pump();
      for (final k in [LogicalKeyboardKey.digit1, LogicalKeyboardKey.digit0, LogicalKeyboardKey.digit0, LogicalKeyboardKey.digit2, LogicalKeyboardKey.enter]) {
        await t.sendKeyEvent(k);
      }
      await settle(t);
      expect(find.text('2.400 د.أ'), findsOneWidget);
      await close(t);
    });

    testWidgets('كيبورد: أسهم وEnter بالبحث، + و Delete على آخر سطر، Esc', (t) async {
      await open(t, size: desk);
      await t.enterText(find.byKey(const Key('search')), 'جبنة');
      await t.pump();
      await press(t, LogicalKeyboardKey.arrowDown);
      await t.testTextInput.receiveAction(TextInputAction.search);
      await settle(t);
      expect(find.text('2.400 د.أ'), findsOneWidget);
      await press(t, LogicalKeyboardKey.numpadAdd);
      expect(find.text('4.800 د.أ'), findsOneWidget);
      await press(t, LogicalKeyboardKey.f6);
      expect(t.widget<TextField>(find.byKey(const Key('received'))).focusNode!.hasFocus, isTrue);
      await press(t, LogicalKeyboardKey.digit5);
      await press(t, LogicalKeyboardKey.delete);
      expect(t.widget<TextField>(find.byKey(const Key('search'))).controller!.text, isEmpty, reason: 'الكتابة بالمستلم ما بتنسرق للبحث');
      expect(t.widget<TextField>(find.byKey(const Key('received'))).focusNode!.hasFocus, isTrue);
      expect(find.text('4.800 د.أ'), findsOneWidget, reason: 'Delete جوّا المستلم ما بتشيل صنف');
      await press(t, LogicalKeyboardKey.f2);
      await press(t, LogicalKeyboardKey.escape);
      expect(find.text('تفريغ السلة؟'), findsOneWidget);
      await t.tap(find.text('إلغاء'));
      await settle(t);
      expect(find.text('4.800 د.أ'), findsOneWidget);
      await press(t, LogicalKeyboardKey.delete);
      expect(find.text('السلة فاضية'), findsOneWidget);
      await close(t);
    });

    testWidgets('كل الشاشات بتفتح بلا Overflow', (t) async {
      for (final size in const [Size(1366, 768), Size(1024, 680), Size(1920, 1080)]) {
        await open(t, size: size);
        await scan(t, '1001');
        await scan(t, '1002');
        await t.enterText(find.byKey(const Key('received')), '99999');
        await t.pump();
        expect(t.takeException(), isNull, reason: '$size سلة معبّاية');
        for (var i = 0; i < 11; i++) {
          await t.ensureVisible(find.byKey(Key('page-$i')));
          await t.tap(find.byKey(Key('page-$i')));
          await settle(t);
          expect(t.takeException(), isNull, reason: '$size صفحة $i');
        }
        await close(t);
      }
    });
  });

  testWidgets('التلفون: شاشات "المزيد" بتفتح بلا Overflow', (t) async {
    await open(t, text: 1.3);
    for (var i = 4; i < 11; i++) {
      await t.tap(find.text('المزيد'));
      await t.pump(const Duration(milliseconds: 300));
      await t.ensureVisible(find.byKey(Key('page-$i')));
      await t.tap(find.byKey(Key('page-$i')));
      await t.pump(const Duration(milliseconds: 300));
      expect(t.takeException(), isNull, reason: 'صفحة $i');
    }
    await close(t);
  });

  testWidgets('طلب زبون جديد: شريط أحمر فوق شاشة البيع، وكبسة بتفتحه، والمقبول ما بيضل ينبّه', (t) async {
    var orders = <dynamic>[];
    server.extra['/orders'] = (_) => reply({'items': orders, 'totalCount': orders.length});
    await open(t);
    expect(find.byKey(const Key('newOrders')), findsNothing);
    Map<String, dynamic> order(int status) => {'id': 'o1', 'customerName': 'أبو علي', 'status': status, 'itemCount': 1, 'createdAtUtc': '2026-12-25T09:59:00', 'estimatedTotal': 3};
    orders = [order(1)];
    await t.pump(const Duration(seconds: 21)); // بلا ما حدا يكبس إشي
    await t.pump(const Duration(milliseconds: 100));
    expect(find.text('طلب جديد من أبو علي'), findsOneWidget);
    await t.tap(find.byKey(const Key('newOrders')));
    await t.pump(const Duration(milliseconds: 300));
    expect(find.byKey(const Key('order-o1')), findsOneWidget);
    expect(find.byKey(const Key('newOrders')), findsNothing, reason: 'هو على الشاشة نفسها');
    orders = [order(2)];
    await t.pump(const Duration(seconds: 21));
    await t.pump(const Duration(milliseconds: 100));
    await t.tap(find.text('بيع'));
    await t.pump(const Duration(milliseconds: 300));
    expect(find.byKey(const Key('newOrders')), findsNothing);
    await close(t);
  });

  testWidgets('طلب جاهز: بينزل بسعر الجهاز وبيتسكّر مع البيعة، والناقص بينذكر', (t) async {
    server.extra['/prepared-orders'] = (_) => reply([
          {
            'id': 'o1', 'ticketNumber': 7, 'note': 'أبو أحمد', 'preparedByName': 'سامي', 'createdAtUtc': '2026-12-25T09:00:00', 'estimatedTotal': 99, //
            'items': [
              {'productId': '2', 'productUnitId': '2-u', 'productName': 'جبنة', 'unitName': 'حبة', 'quantity': 2, 'unitPriceSnapshot': 50},
              {'productId': 'zz', 'productUnitId': 'zz', 'productName': 'صنف انحذف', 'unitName': 'حبة', 'quantity': 1, 'unitPriceSnapshot': 1},
            ],
          }
        ]);
    await open(t);
    await t.ensureVisible(find.byKey(const Key('tool-orders')));
    await t.tap(find.byKey(const Key('tool-orders')));
    await t.pump(const Duration(milliseconds: 400));
    await t.pump(const Duration(milliseconds: 400));
    await t.tap(find.byKey(const Key('order-7')));
    await t.pump(const Duration(milliseconds: 400));
    await t.pump(const Duration(milliseconds: 400));
    expect(find.text('4.800 د.أ'), findsOneWidget);
    expect(find.textContaining('صنف انحذف'), findsOneWidget);
    await t.tap(find.byKey(const Key('complete')));
    await t.pump(const Duration(milliseconds: 300));
    expect(server.sales.values.single['preparedOrderId'], 'o1');
    await scan(t, '1002');
    await t.tap(find.byKey(const Key('complete')));
    await t.pump(const Duration(milliseconds: 300));
    expect(server.sales.values.last['preparedOrderId'], isNull, reason: 'الطلب للبيعة تبعته بس');
    await close(t);
  });

  testWidgets('فتح الصندوق بلا نت: بينحفظ بوقته وبسببه، وبينبعت مرة وحدة لما يرجع النت', (t) async {
    await open(t);
    server.offline = true;
    await t.ensureVisible(find.byKey(const Key('tool-drawer')));
    await t.tap(find.byKey(const Key('tool-drawer')));
    await t.pump(const Duration(milliseconds: 400));
    await t.tap(find.text('صرف فكة'));
    await t.pump(const Duration(milliseconds: 400));
    await t.pump(const Duration(milliseconds: 400));
    expect(find.textContaining('بينبعت لما يرجع النت'), findsOneWidget);
    server.offline = false;
    server.extra['/cash-drawer/open-events'] = (_) => reply({}, 201);
    for (var i = 0; i < 2; i++) {
      await t.tap(find.byTooltip('مزامنة الآن'));
      await t.pump(const Duration(milliseconds: 400));
      await t.pump(const Duration(milliseconds: 400));
    }
    final sent = server.bodies['/cash-drawer/open-events']!;
    expect(sent, hasLength(1));
    expect(sent.single['reason'], 'صرف فكة');
    expect(sent.single['occurredAtUtc'], startsWith('2026-12-25T10:0'));
    await close(t);
  });

  testWidgets('رقم الزبون بينبعت مع البيعة، ورقم غلط بينرفض', (t) async {
    await open(t);
    await scan(t, '1002');
    await t.ensureVisible(find.byKey(const Key('tool-customer')));
    await t.tap(find.byKey(const Key('tool-customer')));
    await t.pump(const Duration(milliseconds: 400));
    await t.enterText(find.byKey(const Key('customerPhone')), '12');
    await t.tap(find.text('تم'));
    await t.pump();
    expect(find.textContaining('مش مزبوط'), findsOneWidget);
    await t.enterText(find.byKey(const Key('customerPhone')), '٠٧٩١٢٣٤٥٦٧');
    await t.tap(find.text('تم'));
    await t.pump(const Duration(milliseconds: 400));
    await t.tap(find.byKey(const Key('complete')));
    await t.pump(const Duration(milliseconds: 300));
    expect(server.sales.values.single['customerPhone'], '0791234567');
    await close(t);
  });

  group('عنوان السيرفر', () {
    const prefix = 'http://192.168.1.20:5000/api/v1';
    late List<http.BaseRequest> asked;
    setUp(() {
      asked = [];
      server.onRequest = asked.add;
    });
    Future<void> connect(WidgetTester t, String address) async {
      await t.enterText(find.byKey(const Key('server')), address);
      await t.ensureVisible(find.byKey(const Key('connect')));
      await t.tap(find.byKey(const Key('connect')));
      for (var i = 0; i < 8; i++) {
        await t.pump(const Duration(milliseconds: 60));
      }
    }

    for (final (size, text) in const [(Size(320, 640), 1.4), (Size(1180, 820), 1.0)]) {
      testWidgets('أول تشغيل ${size.width.toInt()}: بيتجرّب، بينحفظ، وبيتذكّره', (t) async {
        freshDevice(signedIn: false, server: null);
        await open(t, size: size, text: text);
        expect(find.byKey(const Key('username')), findsNothing);

        await connect(t, 'http://shop.example.com');
        expect(find.textContaining('لازم https'), findsOneWidget);
        expect(asked, isEmpty, reason: 'ولا طلب بيطلع لعنوان مرفوض');

        server.offline = true;
        await connect(t, '192.168.1.20');
        expect(find.textContaining('ما في رد'), findsOneWidget);
        expect(await DeviceStore().read('server'), isNull);

        server.offline = false;
        await connect(t, '192.168.1.20');
        expect(find.byKey(const Key('username')), findsOneWidget);
        expect(find.textContaining('السيرفر: '), findsOneWidget);
        expect(asked.map((r) => '${r.url}'), everyElement('$prefix/system/time-settings'));
        expect(t.takeException(), isNull);

        await t.pumpWidget(const SizedBox());
        await open(t, size: size, text: text);
        expect(find.byKey(const Key('username')), findsOneWidget, reason: 'ما بيسأل مرة تانية');

        // قائمة المحفوظ: الأحدث رقم 1، وكبسة بترجّع القديم وبتطلّعه لفوق.
        await t.ensureVisible(find.byKey(const Key('changeServer')));
        await t.tap(find.byKey(const Key('changeServer')));
        await t.pump();
        await connect(t, '10.0.0.7');
        expect(find.textContaining('شبك على السيرفر'), findsOneWidget);
        expect(await ApiClient(appType: 'x', clientName: 'x').servers(), ['http://10.0.0.7:5000/api/v1', prefix]);
        await t.pump(const Duration(seconds: 5)); // رسالة "شبك" بتغطي أسفل الشاشة كم ثانية
        await t.pump(const Duration(seconds: 1));
        await t.ensureVisible(find.byKey(const Key('changeServer')));
        await t.tap(find.byKey(const Key('changeServer')));
        for (var i = 0; i < 8; i++) {
          await t.pump(const Duration(milliseconds: 60));
        }
        expect(find.textContaining('شغّال'), findsNWidgets(2));
        await t.ensureVisible(find.byKey(const Key('saved-2')));
        await t.tap(find.byKey(const Key('saved-2')));
        for (var i = 0; i < 8; i++) {
          await t.pump(const Duration(milliseconds: 60));
        }
        expect(await DeviceStore().read('server'), prefix);
        expect(await ApiClient(appType: 'x', clientName: 'x').servers(), [prefix, 'http://10.0.0.7:5000/api/v1']);
        expect(t.takeException(), isNull);
        await close(t);
      });
    }

    testWidgets('تغيير العنوان مع بيعات معلّقة: بلا تأكيد ما بيتغيّر إشي، ومع التأكيد البيعات بتضل', (t) async {
      freshDevice(signedIn: false);
      final disk = DeviceStore();
      await disk.write('sale.x', '{}');
      await disk.write('catalog', '{}');
      await open(t);
      await t.tap(find.byKey(const Key('changeServer')));
      await t.pump();
      await connect(t, '192.168.1.20');
      expect(find.text('هاد نفس سيرفر المحل؟'), findsOneWidget);
      await t.tap(find.text('إلغاء'));
      await t.pump(const Duration(milliseconds: 400));
      expect(await disk.read('server'), 'http://localhost:5000/api/v1');
      expect(await disk.read('catalog'), isNotNull);

      await connect(t, '192.168.1.20');
      await t.tap(find.byKey(const Key('sameServer')));
      for (var i = 0; i < 8; i++) {
        await t.pump(const Duration(milliseconds: 60));
      }
      expect(await disk.read('server'), prefix);
      expect(await disk.read('catalog'), isNull, reason: 'أسعار سيرفر قديم');
      expect(await disk.read('sale.x'), '{}', reason: 'البيعة المعلّقة ما بتنمسح أبدًا');
      expect(find.byKey(const Key('username')), findsOneWidget);
      expect(asked.every((r) => !r.headers.containsKey('Authorization')), isTrue, reason: 'ولا توكن لعنوان جديد');
      await close(t);
    });
  });

  testWidgets('كبستين سريعات على إتمام البيع = بيعة وحدة', (t) async {
    await open(t);
    await scan(t, '1002');
    await t.tap(find.byKey(const Key('complete')));
    await t.tap(find.byKey(const Key('complete')), warnIfMissed: false);
    await t.pump(const Duration(milliseconds: 200));
    await t.pump(const Duration(milliseconds: 200));
    expect(server.sales, hasLength(1));
    await close(t);
  });

  testWidgets('إرجاع: الدين بينقص أول والباقي بيرجع', (t) async {
    server.extra['/sales/inv'] = (_) => reply({
          'id': 'inv', 'invoiceNumber': 'SI-1', 'totalAmount': 10, 'remainingDebt': 4, //
          'items': [{'saleInvoiceItemId': 'i1', 'productId': '1', 'productName': 'لبن', 'quantity': 3, 'quantityReturned': 0, 'netLineTotal': 10}],
          'refundableByMethod': [{'paymentMethodId': 'cash', 'paymentMethodName': 'Cash', 'amount': 6}],
        });
    server.extra['/sales'] = (r) => reply({'items': [{'id': 'inv', 'invoiceNumber': 'SI-1', 'statusTitle': 'مكتملة', 'createdAtUtc': '2026-12-25T08:00:00', 'totalAmount': 10}]});
    server.extra['/returns'] = (_) => reply({'invoiceNumber': 'RI-1', 'totalRefundedAmount': 2.667}, 201);
    await open(t);
    await t.tap(find.text('إرجاع').last);
    await t.pump(const Duration(milliseconds: 400));
    await t.enterText(find.byKey(const Key('invoiceSearch')), 'SI-1');
    await t.testTextInput.receiveAction(TextInputAction.search);
    await t.pump(const Duration(milliseconds: 100));
    await t.tap(find.textContaining('SI-1 —'));
    await t.pump(const Duration(milliseconds: 100));
    await t.enterText(find.byKey(const Key('qty-1')), '2');
    await t.pump();
    expect(find.text('6.667'), findsOneWidget);
    await t.ensureVisible(find.byKey(const Key('submitReturn')));
    await t.tap(find.byKey(const Key('submitReturn')));
    await t.pump(const Duration(milliseconds: 400));
    await t.tap(find.byKey(const Key('confirmReturn')));
    await t.pump(const Duration(milliseconds: 400));
    await t.pump(const Duration(milliseconds: 400));
    final body = server.bodies['/returns']!.single;
    expect(body['refunds'].single['amount'], 2.667);
    expect(find.textContaining('RI-1'), findsOneWidget);
    await close(t);
  });

  String total(WidgetTester t) => t.widget<Text>(find.byKey(const Key('countedTotal'))).data!;

  for (final size in const [Size(360, 740), Size(1366, 768)]) {
    testWidgets('تقفيل بالفئات: الجهاز بيجمع، نفس المفتاح بعد فشل، وبلا المتوقع ${size.width.toInt()}', (t) async {
      var fail = true;
      server.extra['/cash-closings'] = (_) => fail ? reply({'detail': 'السيرفر وقع'}, 500) : reply({'countedCash': 189.75});
      await open(t, size: size);
      await t.tap(find.text('التقفيل'));
      await t.pump(const Duration(milliseconds: 400));
      await pressClose(t);
      // Enter بينقل على الفئة اللي بعدها، مش على القائمة.
      await t.enterText(find.byKey(const Key('note50')), '1');
      await t.testTextInput.receiveAction(TextInputAction.next);
      await t.pump();
      expect(t.widget<EditableText>(find.descendant(of: find.byKey(const Key('note20')), matching: find.byType(EditableText))).focusNode.hasFocus, isTrue);
      expect(server.bodies['/cash-closings'], isNull); // ولا خانة مكتوبة: ما بينبعت صفر بالغلط
      await count(t, {'note50': '2', 'note20': '٣', 'note1': '4', 'coins': '5,75', 'coinBags': '20'});
      expect(total(t), '189.750 د.أ');
      await pressClose(t);
      fail = false;
      expect(total(t), '189.750 د.أ');
      await pressClose(t);
      final sent = server.bodies['/cash-closings']!;
      expect(sent, hasLength(2));
      expect(sent[0]['clientRequestId'], sent[1]['clientRequestId']);
      expect(sent[1]['countedCash'], 189.75);
      expect(sent[1]['breakdown']['notes'], contains(equals({'value': 20, 'count': 3})));
      expect(sent[1]['breakdown']['coinBags'], 20);
      expect(find.text('انحفظ التقفيل').hitTestable(), findsOneWidget); // ظاهرة فعلًا، مش فوق الشاشة
      expect(find.text('189.750'), findsOneWidget);
      for (final hidden in ['عجز', 'زيادة', 'المتوقّع']) {
        expect(find.textContaining(hidden), findsNothing);
      }
      expect(find.text('مطابق'), findsNothing);
      expect(total(t), '0.000 د.أ');
      // اللي معه صلاحية مراجعة الفرق (صاحب المحل عالكاشير) بيشوفه.
      server.extra['/cash-closings'] = (_) => reply({'expectedCash': 100, 'countedCash': 99.5, 'variance': -0.5});
      await count(t, {'coins': '99.5'});
      await pressClose(t);
      expect(find.text('-0.500'), findsOneWidget);
      await close(t);
    });
  }

  testWidgets('تقفيل والسائق برّا: تحذير باسمه وكم معه، والتراجع ما بيقفّل', (t) async {
    server.extra['/orders/driver-shortages'] = (_) => reply([]);
    server.extra['/orders'] = (_) => reply({'items': [
          {'id': 'o1', 'customerName': 'س', 'status': 2, 'itemCount': 1, 'createdAtUtc': '2026-12-25T09:50:00', 'estimatedTotal': 20, 'delivery': {'driverName': 'خالد', 'amountDue': 20, 'changeFloat': 10}}
        ]});
    server.extra['/cash-closings'] = (_) => reply({'countedCash': 5});
    await open(t);
    await t.tap(find.text('التقفيل'));
    await t.pump(const Duration(milliseconds: 400));
    await count(t, {'coins': '5'});
    await pressClose(t);
    expect(find.textContaining('خالد: لازم يرجّع 30.000'), findsOneWidget);
    await t.tap(find.byKey(const Key('dialogNo')));
    await t.pump(const Duration(milliseconds: 400));
    expect(server.bodies['/cash-closings'], isNull);
    await pressClose(t);
    await t.tap(find.byKey(const Key('dialogYes')));
    await t.pump(const Duration(milliseconds: 600));
    expect(server.bodies['/cash-closings'], hasLength(1));
    await close(t);
  });

  testWidgets('تقفيل: فرق كبير بيطلب إعادة العدّ مرة وحدة، والخانات بتضل', (t) async {
    server.extra['/cash-closings'] = (request) {
      final r = jsonDecode(request.body);
      return r['warnOnLargeDifference'] == true ? reply({'title': 'CashClosing.RecountNeeded', 'detail': 'في فرق كبير'}, 409) : reply({'countedCash': r['countedCash']});
    };
    await open(t);
    await t.tap(find.text('التقفيل'));
    await t.pump(const Duration(milliseconds: 400));
    await count(t, {'note10': '30'});
    await pressClose(t);
    expect(find.text('عُدّ مرة تانية'), findsOneWidget);
    await t.tap(find.byKey(const Key('dialogNo')));
    await t.pump(const Duration(milliseconds: 400));
    expect(total(t), '300.000 د.أ');
    await count(t, {'note10': '3'});
    await pressClose(t);
    expect(find.text('انحفظ التقفيل'), findsOneWidget);
    final sent = server.bodies['/cash-closings']!;
    expect(sent.map((b) => (b['countedCash'], b['warnOnLargeDifference'])), [(300, true), (30, false)]);
    expect(sent[0]['clientRequestId'], sent[1]['clientRequestId']);

    // التقفيل اللي بعده بيرجع ينبّه، و"متأكد" بيقفّل فورًا بلا إعادة كتابة.
    await count(t, {'note5': '40'});
    await pressClose(t);
    await t.tap(find.byKey(const Key('dialogYes')));
    await t.pump(const Duration(milliseconds: 400));
    expect(sent, hasLength(4));
    expect(sent[3]['warnOnLargeDifference'], false);
    expect(sent[3]['countedCash'], 200);
    await close(t);
  });
}
