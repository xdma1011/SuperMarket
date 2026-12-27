// الشاشات بسيرفر وهمي (MockClient): ما في نص بينقص ولا Overflow على تلفون صغير بخط كبير، والدخول المنتهي بيرجّع لشاشة الدخول.
import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:supermarket_customer_app/theme/arabic_labels.dart';
import 'package:supermarket_customer_app/main.dart';

const _session = {'customer_access_token': 't', 'customer_id': 'c1', 'customer_phone': '0791234567'};
const _branch = {'selected_branch_id': 'b1', 'selected_branch_name': 'فرع اسمه طويل جدًا جدًا للتجربة'};

http.Response _json(Object body, [int status = 200]) =>
    http.Response.bytes(utf8.encode(jsonEncode(body)), status, headers: {'content-type': 'application/json'});

class _Server {
  final List<http.Request> requests = [];
  bool sessionExpired = false;

  Future<http.Response> call(http.Request r) async {
    requests.add(r);
    final p = r.url.path;
    if (sessionExpired && !p.contains('/catalog/') && !p.contains('/auth/')) return _json({'detail': 'سجّل دخول'}, 401);
    if (p.endsWith('/catalog/categories')) return _json([{'id': 'g1', 'name': 'ألبان'}, {'id': 'g2', 'name': 'معلبات ومواد تموينية'}]);
    if (p.endsWith('/catalog/products')) {
      return _json({
        'items': [
          for (var i = 0; i < 6; i++)
            {
              'productId': 'p$i',
              'name': 'صنف $i باسم طويل كتير لازم ينقص بنقط',
              'categoryName': 'ألبان',
              'price': 1234.125 + i,
              'baseUnitId': 'u$i',
              'baseUnitName': 'كيلوغرام',
              if (i == 0) 'activePromotionTitle': 'عرض اسمه طويل كتير: 3 بسعر 2 لنهاية الشهر',
            }
        ],
        'totalCount': 6,
        'pageNumber': 1,
        'totalPages': 1,
      });
    }
    if (p.endsWith('/orders/customers/c1')) {
      return _json({
        'items': [
          for (var s = 1; s <= 4; s++)
            {'id': 'o$s', 'status': s, 'estimatedTotal': 12.5, 'itemCount': 3, 'createdAtUtc': '2026-12-23T10:00:00'}
        ],
        'totalCount': 4,
        'totalPages': 1,
      });
    }
    if (p.endsWith('/customer-view')) {
      return _json({
        'id': 'o3',
        'status': 3,
        'items': [
          {'productId': 'p', 'productName': 'موز', 'unitName': 'كيلو', 'quantity': 1.25, 'estimatedUnitPrice': 2}
        ],
        'createdAtUtc': '2026-12-23T10:00:00',
        'couponCode': 'SAVE',
        'couponDiscount': 0.5,
      });
    }
    if (p.endsWith('/coupons')) {
      return _json([
        for (final code in ['EID', 'SAVE10'])
          {
            'code': code, 'title': 'خصم العيد على كل المشتريات باسم طويل كتير', 'discountDescription': 'خصم 10% لحد 3 دنانير', 'minOrderAmount': 5, //
            'endAtUtc': '2027-01-15T00:00:00', 'remainingUses': 2, 'isPersonal': false,
          }
      ]);
    }
    if (p.endsWith('/qr-token')) return _json({'qrToken': 'QR'});
    if (p.endsWith('/loyalty-balance')) return _json({'balance': 120});
    if (p.endsWith('/orders') && r.method == 'POST') return _json({'orderId': 'new'}, 201);
    return _json({}, 404);
  }
}

Future<void> _run(WidgetTester tester, _Server server, Map<String, String> storage, Future<void> Function() body,
    {Size size = const Size(320, 640), double textScale = 1.4}) async {
  FlutterSecureStorage.setMockInitialValues(storage);
  tester.view.physicalSize = size;
  tester.view.devicePixelRatio = 1;
  tester.platformDispatcher.textScaleFactorTestValue = textScale;
  addTearDown(tester.view.reset);
  addTearDown(tester.platformDispatcher.clearAllTestValues);
  await http.runWithClient(() async {
    await tester.pumpWidget(const SupermarketCustomerApp());
    await tester.pumpAndSettle();
    await body();
  }, () => MockClient(server.call));
}

void main() {
  // الخط الحقيقي: خط الاختبار الافتراضي مربعات عريضة وبيعطي Overflow كذّاب.
  setUpAll(() async {
    final font = FontLoader('NotoSansArabic')..addFont(rootBundle.load('assets/fonts/NotoSansArabic-Regular.ttf'));
    await font.load();
  });

  for (final size in const [Size(320, 640), Size(412, 915), Size(1024, 768)]) {
    testWidgets('كل الشاشات بلا Overflow على ${size.width.toInt()}×${size.height.toInt()} بخط كبير', (tester) async {
      final server = _Server();
      await _run(tester, server, {..._session, ..._branch}, () async {
        expect(find.textContaining('و1 غيره'), findsOneWidget, reason: 'بانر الكوبونات');
        await tester.scrollUntilVisible(find.text('أضف').first, 80, scrollable: find.byType(Scrollable).last);
        await tester.pumpAndSettle();
        await tester.tap(find.text('أضف').first);
        await tester.pumpAndSettle();
        await tester.tap(find.byTooltip('زيد').first);
        await tester.pumpAndSettle();
        expect(find.text('2'), findsWidgets); // الكرت وشريط السلة

        await tester.tap(find.text('شوف السلة'));
        await tester.pumpAndSettle();
        await tester.tap(find.text('كمّل الطلب'));
        await tester.pumpAndSettle();
        await tester.scrollUntilVisible(find.text('أرسل الطلب'), 200, scrollable: find.byType(Scrollable).first);
        await tester.pumpAndSettle();
        await tester.tap(find.text('أرسل الطلب'));
        await tester.pumpAndSettle();
        expect(find.text('وصلنا طلبك'), findsOneWidget);

        final body = jsonDecode(server.requests.lastWhere((r) => r.method == 'POST').body) as Map<String, dynamic>;
        expect(body.containsKey('customerPhone'), isFalse, reason: 'الهوية من التوكن بس');
        expect(body['items'][0]['quantity'], 2);

        await tester.tap(find.text('تابع طلبي'));
        await tester.pumpAndSettle();
        expect(find.text('بانتظار الفرع'), findsOneWidget);
        await tester.tap(find.text('عم يتجهّز').first);
        await tester.pumpAndSettle();
        expect(find.textContaining('1.25 كيلو'), findsOneWidget);
        expect(find.text('2.000 د.أ'), findsOneWidget); // 2.5 − 0.5
        await tester.tap(find.byTooltip('رجوع'));
        await tester.pumpAndSettle();

        await tester.tap(find.text('حسابي').last);
        await tester.pumpAndSettle();
        expect(find.text('120'), findsOneWidget);
      }, size: size);
    });
  }

  testWidgets('جلسة منتهية (401): بيطلع لشاشة الدخول برسالة واضحة', (tester) async {
    final server = _Server();
    await _run(tester, server, {..._session, ..._branch}, () async {
      server.sessionExpired = true;
      await tester.tap(find.text('طلباتي'));
      await tester.pumpAndSettle();
      expect(find.textContaining('انتهت جلستك'), findsOneWidget);
      await tester.scrollUntilVisible(find.text('ابعتلي الكود'), 100, scrollable: find.byType(Scrollable).first);
      expect(await const FlutterSecureStorage().read(key: 'customer_access_token'), isNull);
    });
  });

  testWidgets('رقم موبايل غلط ما بينبعت للسيرفر', (tester) async {
    final server = _Server();
    await _run(tester, server, {}, () async {
      await tester.enterText(find.byType(TextField), '12345');
      await tester.tap(find.text('ابعتلي الكود'));
      await tester.pumpAndSettle();
      expect(find.textContaining('رقم موبايل صحيح'), findsOneWidget);
      expect(server.requests, isEmpty);
    }, size: const Size(412, 915), textScale: 1);
  });

  testWidgets('نصوص Flutter الجاهزة عربي (رجوع، لصق)', (tester) async {
    late MaterialLocalizations labels;
    await tester.pumpWidget(MaterialApp(
      localizationsDelegates: const [ArabicLabels.delegate],
      home: Builder(builder: (context) {
        labels = MaterialLocalizations.of(context);
        return const SizedBox();
      }),
    ));
    expect([labels.backButtonTooltip, labels.pasteButtonLabel, labels.copyButtonLabel], ['رجوع', 'لصق', 'نسخ']);
  });
}
