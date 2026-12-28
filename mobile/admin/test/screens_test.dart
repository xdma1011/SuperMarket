import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:shared_preferences_platform_interface/in_memory_shared_preferences_async.dart';
import 'package:shared_preferences_platform_interface/shared_preferences_async_platform_interface.dart';
import 'package:spkt_core/spkt_core.dart';
import 'package:supermarket_admin_mobile/main.dart';

http.Response _json(Object body, [int status = 200]) => http.Response.bytes(utf8.encode(jsonEncode(body)), status);

void main() {
  final asked = <Uri>[];
  var forbidden = false;

  Object? answer(Uri u) {
    final p = u.path.replaceFirst('/api/v1', '');
    return switch (p) {
      '/branches' => {'items': [{'id': 'b1', 'name': 'الفرع الرئيسي', 'isActive': true}, {'id': 'b2', 'name': 'فرع اسمه طويل كتير كتير كتير كتير جدًا', 'isActive': true}]},
      '/system/time-settings' => {'currentOffsetMinutes': 180, 'localNow': '2027-01-01T00:30:00.1234567'},
      '/reports/sales/summary' => {
          'period': {'invoiceCount': 401, 'totalSales': 19913.347, 'totalReturnedAmount': 1178.245, 'netRevenue': 18735.102, 'totalDiscounts': 12.5}, //
          'netRevenueChangePercent': u.queryParameters.containsKey('compareFromUtc') ? -12.345 : null,
        },
      '/reports/sales/voided' => {
          'totalCount': 1, //
          'items': [{'invoiceNumber': 'SI-77', 'voidedByUsername': 'كاشير ١', 'voidReason': 'CustomerCancelled', 'voidedAtUtc': '2026-12-31T21:10:00', 'totalAmount': 8.25}],
        },
      '/reports/returns/recent' || '/reports/discounts/manual' => {'totalCount': 0, 'items': <Object>[]},
      '/reports/cashiers/drawer-opens' => {
          'totalCount': 2, //
          'items': [
            {'username': 'أ', 'openCount': 3, 'withoutReasonCount': 2, 'recentReasons': null, 'lastOpenedAtUtc': '2026-12-31T21:10:00'},
            {'username': 'ب', 'openCount': 4, 'withoutReasonCount': 0, 'recentReasons': 'صرف', 'lastOpenedAtUtc': '2026-12-31T21:10:00'},
          ],
        },
      '/reports/cashiers/best' => {'totalCount': 1, 'items': [{'cashierUserId': 'c1', 'cashierUsername': 'سامي', 'invoiceCount': 30, 'totalSales': 812.5}]},
      '/reports/cashiers/variance' => {
          'totalCount': 2, //
          'items': [
            {'userId': 'c1', 'username': 'سامي', 'closingsCount': 3, 'deficitCount': 1, 'totalVariance': -4.25},
            {'userId': 'c2', 'username': 'رامي', 'closingsCount': 1, 'deficitCount': 1, 'totalVariance': -99.463},
          ],
        },
      '/cash-closings' => {
          'items': [
            {'businessDate': '2026-12-31', 'shiftNumber': 2, 'variance': 1.25, 'closedAtUtc': '2026-12-31T21:00:00', 'expectedCash': 1, 'countedCash': 2.25, 'unexplainedVariance': 0, 'pendingSalesCount': 0, 'pendingSalesAmount': 0},
            {'businessDate': '2026-12-31', 'shiftNumber': 1, 'variance': -99.463, 'closedAtUtc': '2026-12-31T20:00:00', 'expectedCash': 199.463, 'countedCash': 100, 'unexplainedVariance': -9.463, 'pendingSalesCount': 2, 'pendingSalesAmount': 7.5},
            {'businessDate': '2026-12-30', 'shiftNumber': 1, 'variance': 0, 'closedAtUtc': '2026-12-30T20:00:00', 'expectedCash': 5, 'countedCash': 5, 'unexplainedVariance': 0, 'pendingSalesCount': 0, 'pendingSalesAmount': 0},
          ],
        },
      '/finance/profit-statement' => {
          'netRevenue': 18735.102, 'costOfGoodsSold': 12922.1312869, 'itemsExcludedNoCostHistory': 0, 'grossProfit': 5812.9707131, 'totalExpenses': 328.684, //
          'expensesByType': [{'typeName': 'إيجار', 'amount': 328.684}], 'stocktakeSurplusValue': 29.81, 'stocktakeShortageValue': 42.85, 'stocktakeMovementsExcludedNoCostHistory': 0,
          'wasteLossValue': 77.76, 'wasteMovementsExcludedNoCostHistory': 0, 'netProfit': -5263.0699581, 'complimentaryCostValue': 130.4, 'complimentaryMovementsExcludedNoCostHistory': 0, 'estimatedCostItemsCount': 2, 'negativeStockCostCorrection': 7.5,
        },
      '/partners' => [{'fullName': 'شريك وهمي', 'typeTitle': 'مضارب', 'isActive': true, 'speculativeProfitPercent': 25.5, 'capitalBalance': 0, 'sharesTotal': 100, 'withdrawalsTotal': 150.5, 'atCostDeductedTotal': 0, 'reinvestedTotal': 0, 'currentBalance': -50.5}],
      '/partners/statements' => [{'id': 's1', 'year': 2026, 'month': 11, 'netProfit': 5263.07, 'staleSinceUtc': '2026-12-01T00:00:00'}],
      '/partners/statements/s1' => {'netProfit': 5263.07, 'unallocatedAmount': 0, 'uncostedItemsCount': 0, 'staleReason': 'مصروف جديد', 'lines': [{'partnerName': 'شريك وهمي', 'typeTitle': 'مضارب', 'capitalBalance': 0, 'sharePercent': 25.5, 'shareAmount': 1342.083, 'lossCarriedIn': 3.5, 'lossCarriedOut': 0}]},
      '/sales/customer-debts' => {'grandTotalDebt': 17275.115, 'customers': [{'customerName': 'زبون', 'unpaidInvoiceCount': 2, 'remainingDebt': 17275.115}]},
      '/purchase-invoices/supplier-debts' => {'grandTotalDebt': 5, 'suppliers': [{'supplierName': 'مورد', 'unpaidInvoiceCount': 1, 'remainingDebt': 5}]},
      '/notifications/summary' => {'unreadCritical': 4, 'unreadWarning': 5, 'unreadInfo': 6},
      '/notifications' => {'items': [{'id': 'n1', 'title': 'تنبيه', 'message': 'نص', 'severity': 'Critical', 'createdAtUtc': '2026-12-24T21:52:24.1753123'}]},
      '/notifications/n1/read' => <String, Object>{},
      _ => null,
    };
  }

  setUp(() {
    asked.clear();
    forbidden = false;
    SharedPreferencesAsyncPlatform.instance = InMemorySharedPreferencesAsync.withData({'server': 'http://localhost:5000/api/v1'});
    FlutterSecureStorage.setMockInitialValues({'session': jsonEncode({'accessToken': 't', 'refreshToken': 'r', 'userId': 'u', 'fullName': 'م', 'branchId': 'b1'})});
  });

  Future<void> settle(WidgetTester t) async {
    for (var i = 0; i < 8; i++) {
      await t.pump(const Duration(milliseconds: 60));
    }
  }

  Future<void> open(WidgetTester t, double text) async {
    t.view
      ..physicalSize = const Size(360, 740)
      ..devicePixelRatio = 1;
    t.platformDispatcher.textScaleFactorTestValue = text;
    addTearDown(t.view.reset);
    addTearDown(t.platformDispatcher.clearTextScaleFactorTestValue);
    final client = MockClient((r) async {
      asked.add(r.url);
      if (forbidden && (r.url.path.contains('/finance/') || r.url.path.endsWith('/read'))) return _json({}, 403);
      final a = answer(r.url);
      return a == null ? _json({'detail': 'مش موجود'}, 404) : _json(a);
    });
    await t.pumpWidget(AdminMobileApp(api: ApiClient(appType: 'Admin', clientName: 'AdminMobile', httpClient: client)));
    await settle(t);
  }

  for (final text in [1.0, 1.3]) {
    testWidgets('كل الصفحات بتعرض أرقام السيرفر (خط $text)', (t) async {
      await open(t, text);
      expect(find.text('18,735.102'), findsOneWidget);
      expect(find.text('أقل من مبارح لهالساعة بـ12.3%'), findsOneWidget);
      final day = asked.where((u) => u.path.endsWith('/sales/summary')).first.queryParameters;
      expect(day['fromUtc'], '2026-12-31T21:00:00.000Z', reason: 'يوم المحل 1/1 ببلّش 21:00 UTC');
      expect(day['toUtc'], '2027-01-01T21:00:00.000Z');
      expect(day['compareFromUtc'], '2026-12-30T21:00:00.000Z');
      expect(day['compareToUtc'], startsWith('2026-12-30T21:30:00'), reason: 'مبارح لنفس الساعة، مش اليوم كامل');
      expect(asked.singleWhere((u) => u.path.endsWith('/cash-closings')).queryParameters['sortDirection'], 'desc', reason: 'بلاه بيطلعوا أقدم تقفيلات');
      await t.scrollUntilVisible(find.text('عجز'), 150, scrollable: find.byType(Scrollable).last);
      expect(find.text('-99.463'), findsOneWidget);
      expect(find.text('+1.250'), findsOneWidget);
      expect(find.text('زيادة'), findsOneWidget);

      await t.tap(find.text('الربح'));
      await settle(t);
      expect(asked.last.queryParameters, {'branchId': 'b1', 'year': '2027', 'month': '1'});
      expect(find.textContaining('2 بند تكلفته'), findsOneWidget);
      expect(find.text('خسارة الشهر'), findsOneWidget);
      expect(find.text('-5,263.070'), findsWidgets);
      await t.scrollUntilVisible(find.text('صافي الربح'), 100, scrollable: find.byType(Scrollable).last);
      expect(find.text('-7.500'), findsOneWidget, reason: 'فرق البيع بالسالب');
      expect(find.text('+29.810'), findsOneWidget);
      await t.tap(find.byTooltip('الشهر السابق'));
      await settle(t);
      expect(asked.last.queryParameters, {'branchId': 'b1', 'year': '2026', 'month': '12'});

      await t.tap(find.text('الشركاء'));
      await settle(t);
      expect(find.text('-50.500'), findsOneWidget);
      expect(find.text('25.5%'), findsOneWidget);
      await t.scrollUntilVisible(find.text('كشف 11 / 2026'), 100, scrollable: find.byType(Scrollable).last);
      await t.ensureVisible(find.text('كشف 11 / 2026'));
      await t.pump();
      await t.tap(find.text('كشف 11 / 2026'));
      await settle(t);
      await settle(t);
      expect(find.text('1,342.083'), findsOneWidget);
      await t.tap(find.byType(BackButton));
      await settle(t);
      await settle(t);

      await t.tap(find.text('الديون'));
      await settle(t);
      expect(find.text('17,275.115'), findsNWidgets(2));
      await t.tap(find.byKey(const Key('suppliers')));
      await settle(t);
      expect(find.text('مورد'), findsOneWidget);
      await t.tap(find.text('التنبيهات'));
      await settle(t);
      expect(find.text('2026-12-25 00:52'), findsOneWidget);
      await t.tap(find.byKey(const Key('filter-Critical')));
      await settle(t);
      expect(asked.lastWhere((u) => u.path.endsWith('/notifications')).queryParameters['severity'], 'Critical');
      expect(t.takeException(), isNull);
    });
  }

  testWidgets('رقابة اليوم: العدد من السيرفر، وكبسة بتفتح التفاصيل', (t) async {
    await open(t, 1.3);
    expect(find.descendant(of: find.byKey(const Key('watch-drawer')), matching: find.text('7')), findsOneWidget, reason: 'مجموع فتحات كل المستخدمين');
    expect(t.widget<InkWell>(find.byKey(const Key('watch-discounts'))).onTap, isNull);
    await t.ensureVisible(find.byKey(const Key('watch-voids')));
    await t.tap(find.byKey(const Key('watch-voids')));
    await settle(t);
    await settle(t);
    expect(find.text('SI-77'), findsOneWidget);
    expect(find.text('كاشير ١ · الزبون لغى'), findsOneWidget);
    expect(find.text('اليوم 00:10'), findsOneWidget);
    expect(t.takeException(), isNull);
  });

  testWidgets('الكاشيرية: بيع كل واحد وفرقه، واللي قفّل بلا بيع بيبين، وفلتر الفروقات', (t) async {
    await open(t, 1.3);
    await t.scrollUntilVisible(find.byKey(const Key('closings')), 150, scrollable: find.byType(Scrollable).last);
    await t.ensureVisible(find.byKey(const Key('closings')));
    await t.pump();
    await t.tap(find.byKey(const Key('closings')));
    await settle(t);
    await settle(t);
    expect(find.text('سامي'), findsOneWidget);
    expect(find.text('812.500'), findsOneWidget);
    expect(find.text('-4.250'), findsOneWidget);
    expect(find.text('رامي'), findsOneWidget);
    expect(asked.lastWhere((u) => u.path.endsWith('/cashiers/best')).queryParameters['fromUtc'], '2026-12-31T21:00:00.000Z');
    final page = find.byType(Scrollable).last;
    await t.scrollUntilVisible(find.byKey(const Key('onlyVariance')), 100, scrollable: page);
    await t.tap(find.byKey(const Key('onlyVariance')));
    await settle(t);
    await t.scrollUntilVisible(find.text('بيعات كانت معلّقة'), 100, scrollable: page);
    expect(find.text('-9.463'), findsOneWidget);
    expect(find.text('مطابق'), findsNothing);
    await t.tap(find.text('الشهر'));
    await settle(t);
    expect(asked.lastWhere((u) => u.path.endsWith('/cashiers/best')).queryParameters['fromUtc'], '2026-12-31T21:00:00.000Z');
    expect(t.takeException(), isNull);
  });

  testWidgets('«راجعته»: بيتعلّم عند السيرفر، والعدّاد بينزل، وفشله بيبين وما بيغيّر إشي', (t) async {
    await open(t, 1.3);
    await t.tap(find.text('التنبيهات'));
    await settle(t);
    forbidden = true;
    await t.tap(find.byKey(const Key('review-n1')));
    await settle(t);
    expect(find.text('ما عندك صلاحية لهالعملية.'), findsOneWidget);
    expect(find.byKey(const Key('review-n1')), findsOneWidget);
    forbidden = false;
    await t.tap(find.byKey(const Key('review-n1')));
    await settle(t);
    expect(asked.any((u) => u.path.endsWith('/notifications/n1/read')), isTrue);
    expect(find.byKey(const Key('review-n1')), findsNothing);
    expect(find.descendant(of: find.byKey(const Key('filter-Critical')), matching: find.text('3')), findsOneWidget);
    expect(t.takeException(), isNull);
  });

  testWidgets('تغيير الفرع بيعيد تحميل أرقامه', (t) async {
    await open(t, 1);
    await t.tap(find.byKey(const Key('branch')));
    await settle(t);
    await settle(t);
    await t.tap(find.textContaining('فرع اسمه طويل'));
    await settle(t);
    await settle(t);
    expect(asked.lastWhere((u) => u.path.endsWith('/sales/summary')).queryParameters['branchId'], 'b2');
    expect(t.takeException(), isNull);
  });

  testWidgets('أول تشغيل: بيسأل عن السيرفر، وبعد الاتصال شاشة الدخول', (t) async {
    SharedPreferencesAsyncPlatform.instance = InMemorySharedPreferencesAsync.empty();
    FlutterSecureStorage.setMockInitialValues({});
    await open(t, 1.3);
    await t.enterText(find.byKey(const Key('server')), '192.168.1.20');
    await t.ensureVisible(find.byKey(const Key('connect')));
    await t.tap(find.byKey(const Key('connect')));
    await settle(t);
    // رد السيرفر الوهمي هون بلا serverUtcNow: مش سيرفرنا، فما بينحفظ.
    expect(find.textContaining('مش سيرفر المحل'), findsOneWidget);
    expect('${asked.single}', 'http://192.168.1.20:5000/api/v1/system/time-settings');
    expect(find.byKey(const Key('username')), findsNothing);
    expect(t.takeException(), isNull);
  });

  testWidgets('بلا صلاحية مالية: رسالة واضحة مش صفر', (t) async {
    forbidden = true;
    await open(t, 1);
    await t.tap(find.text('الربح'));
    await settle(t);
    expect(find.text('ما عندك صلاحية لهالعملية.'), findsOneWidget);
    expect(find.textContaining('0.000'), findsNothing);
  });
}
