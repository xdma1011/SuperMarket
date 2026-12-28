import 'dart:convert';
import 'dart:math';

import 'package:flutter/material.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:shared_preferences_platform_interface/in_memory_shared_preferences_async.dart';
import 'package:shared_preferences_platform_interface/shared_preferences_async_platform_interface.dart';
import 'package:spkt_core/spkt_core.dart';
import 'package:supermarket_admin_mobile/pages/shelf_check_page.dart';
import 'package:supermarket_admin_mobile/shop_clock.dart';

void main() {
  final asked = <http.Request>[];
  var rice = 40.0;
  Map<String, Object> row(String id, String name, num q) => {'productId': id, 'productName': name, 'categoryName': 'مواد', 'branchId': 'b1', 'branchName': 'ف', 'quantityOnHand': q, 'baseUnitName': 'حبة'};

  Object? answer(http.Request r) {
    final p = r.url.path.replaceFirst('/api/v1', ''), search = r.url.queryParameters['search'];
    if (p == '/inventory/current-stock') {
      final all = [row('1', 'رز بسمتي', rice), row('2', 'جبنة بيضا', 7.5), row('3', 'زيت [عرض]', -3)];
      final found = search == null ? all : all.where((x) => x['productName'] == search && !search.contains('[')).toList();
      return {'items': found, 'totalCount': found.length};
    }
    if (p == '/reports/products/consumption-levels') return {'items': [{'productId': '1', 'quantitySold': 6}, {'productId': '2', 'quantitySold': 0}]};
    if (p == '/products/1/units') return [{'unitName': 'حبة', 'conversionFactorToBase': 1}, {'unitName': 'كرتونة', 'conversionFactorToBase': 12}];
    if (p.endsWith('/units')) return [{'unitName': 'حبة', 'conversionFactorToBase': 1}];
    if (p == '/products/by-barcode/6251234' || p == '/products/by-barcode/0123456789012') return {'productId': '2', 'productName': 'جبنة بيضا'};
    if (p == '/products/by-barcode/999') return {'productId': '9', 'productName': 'طحينية'};
    return null;
  }

  setUp(() {
    asked.clear();
    rice = 40;
    SharedPreferencesAsyncPlatform.instance = InMemorySharedPreferencesAsync.withData({'server': 'http://localhost:5000/api/v1'});
    FlutterSecureStorage.setMockInitialValues({'session': jsonEncode({'accessToken': 't', 'refreshToken': 'r', 'userId': 'u', 'fullName': 'م', 'branchId': 'b1'})});
  });

  ValueChanged<String>? camera;
  Future<void> open(WidgetTester t, {double text = 1, bool scan = false}) async {
    t.view
      ..physicalSize = const Size(360, 740)
      ..devicePixelRatio = 1;
    t.platformDispatcher.textScaleFactorTestValue = text;
    addTearDown(t.view.reset);
    addTearDown(t.platformDispatcher.clearTextScaleFactorTestValue);
    final api = ApiClient(
        appType: 'Admin',
        clientName: 'AdminMobile',
        httpClient: MockClient((r) async {
          asked.add(r);
          final a = answer(r);
          return http.Response.bytes(utf8.encode(jsonEncode(a ?? {'detail': 'مش موجود'})), a == null ? 404 : 200);
        }));
    await t.runAsync(api.restore);
    await t.pumpWidget(SpktApp(title: 'x', home: ShelfCheckPage(api: api, branchId: 'b1', clock: ShopClock.fromJson({'localNow': '2027-01-01T10:00:00', 'currentOffsetMinutes': 180}), random: Random(1), scan: scan, camera: (onCode) {
      camera = onCode;
      return const ColoredBox(color: Colors.grey);
    })));
    await t.pumpAndSettle();
  }

  testWidgets('الرقم بيبين فورًا بالكرتونة والحبة، والفرق ملاحظة بس: ولا طلب بيغيّر المخزون', (t) async {
    await open(t);
    expect(find.byKey(const Key('item-1')), findsOneWidget, reason: 'مقترح لأنه انباع');
    expect(find.byKey(const Key('item-2')), findsNothing, reason: 'ما انباع منه إشي');
    rice = 38; // انباع حبتين بعد ما تحمّلت القائمة
    await t.tap(find.byKey(const Key('item-1')));
    await t.pumpAndSettle();
    expect(find.text('38'), findsOneWidget, reason: 'الرقم لحظة الفتح، مش القديم');
    expect(find.text('يعني 3 كرتونة + 2 حبة'), findsOneWidget);
    await t.enterText(find.byKey(const Key('countPacks')), '٢');
    await t.enterText(find.byKey(const Key('countPieces')), '9');
    await t.pumpAndSettle();
    expect(find.text('ناقص 5 حبة'), findsOneWidget);
    await t.ensureVisible(find.byKey(const Key('shelfSave')));
    await t.tap(find.byKey(const Key('shelfSave')));
    await t.pumpAndSettle();
    expect(find.text('ناقص 5 حبة'), findsOneWidget);
    // لقى الكرتونة: فحص جديد بيحل محل الملاحظة.
    await t.tap(find.byTooltip('افحصه مرة تانية'));
    await t.pumpAndSettle();
    await t.tap(find.byKey(const Key('shelfOk')));
    await t.pumpAndSettle();
    expect(find.text('مطابق'), findsOneWidget);
    expect(find.text('ناقص 5 حبة'), findsNothing);
    expect(asked.where((r) => r.method != 'GET'), isEmpty);
    await open(t);
    expect(find.text('مطابق'), findsOneWidget, reason: 'الملاحظة بتضل بعد التسكير');
  });

  testWidgets('البحث بيتجاهل الهمزات والتاء المربوطة، وبيلاقي بالباركود (خط كبير)', (t) async {
    await open(t, text: 1.3);
    await t.enterText(find.byKey(const Key('shelfSearch')), 'جبنه');
    await t.pumpAndSettle();
    expect(find.byKey(const Key('item-2')), findsOneWidget);
    await t.enterText(find.byKey(const Key('shelfSearch')), 'ما في هيك');
    await t.pumpAndSettle();
    expect(find.textContaining('ما لقينا'), findsOneWidget);
    await t.enterText(find.byKey(const Key('shelfSearch')), '٦٢٥١٢٣٤');
    await t.pump(const Duration(milliseconds: 500));
    await t.pumpAndSettle();
    await t.tap(find.byKey(const Key('item-2')));
    await t.pumpAndSettle();
    expect(find.text('7.5'), findsWidgets);
    expect(find.byKey(const Key('countPacks')), findsNothing, reason: 'صنف بلا كرتونة');
  });

  testWidgets('رصيد سالب واسم فيه رموز البحث: بينفتح، وما في «مطابق» على رقم مستحيل', (t) async {
    await open(t);
    await t.enterText(find.byKey(const Key('shelfSearch')), 'زيت');
    await t.pumpAndSettle();
    await t.tap(find.byKey(const Key('item-3')));
    await t.pumpAndSettle();
    expect(find.textContaining('الرقم سالب'), findsOneWidget);
    expect(find.byKey(const Key('shelfOk')), findsNothing);
  });

  testWidgets('ماشي جنب الرف: مسح بيفتح العدّ فورًا، وبعد الحفظ الكاميرا جاهزة للي بعده', (t) async {
    await open(t, scan: true);
    expect(find.text('امسح باركود الصنف'), findsOneWidget, reason: 'زر الرئيسية بيفتح الكاميرا مباشرة');
    camera!('6251234');
    camera!('6251234'); // الكاميرا بتقرا نفس العلبة كذا مرة بالثانية
    await t.pumpAndSettle();
    expect(asked.where((r) => r.url.path.contains('by-barcode')), hasLength(1));
    expect(find.text('جبنة بيضا'), findsOneWidget);
    expect(find.text('7.5'), findsOneWidget);
    camera!('999'); // إشي تاني مر قدامها وهو عم يعدّ
    await t.pumpAndSettle();
    expect(find.text('جبنة بيضا'), findsOneWidget);
    await t.tap(find.byKey(const Key('shelfOk')));
    await t.pumpAndSettle();
    camera!('6251234'); // لسا قدام الكاميرا: ما بينفتح لحاله
    await t.pumpAndSettle();
    expect(find.byKey(const Key('shelfOk')), findsNothing);

    // معرّف بس ما دخل المخزون أبدًا: المتوقع صفر، وبينكتب اللي لقاه.
    camera!('999');
    await t.pumpAndSettle();
    expect(find.text('طحينية'), findsOneWidget);
    await t.enterText(find.byKey(const Key('countPieces')), '4');
    await t.pumpAndSettle();
    expect(find.text('زايد 4 حبة'), findsOneWidget);
    await t.ensureVisible(find.byKey(const Key('shelfSave')));
    await t.tap(find.byKey(const Key('shelfSave')));
    await t.pumpAndSettle();

    camera!('55501');
    await t.pumpAndSettle();
    expect(find.textContaining('55501 مش معرّف'), findsOneWidget);
    camera!('123456789012'); // UPC انحفظ بصفر بالأول
    await t.pumpAndSettle();
    expect(find.text('جبنة بيضا'), findsOneWidget);
    Navigator.of(t.element(find.byKey(const Key('shelfOk')))).pop();
    await t.pumpAndSettle();
    await t.tap(find.byType(BackButton));
    await t.pumpAndSettle();
    await t.scrollUntilVisible(find.text('زايد 4 حبة'), 150, scrollable: find.byType(Scrollable).last);
    expect(find.text('مطابق'), findsOneWidget);
    expect(asked.where((r) => r.method != 'GET'), isEmpty);
  });
}
