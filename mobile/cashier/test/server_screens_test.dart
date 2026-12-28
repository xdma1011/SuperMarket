// الشاشات اللي بتشتغل بنت بس: إلغاء، بحث بالوقت، سحب شريك، رفع فاتورة مورد. كل وحدة على تلفون بخط كبير وعلى شاشة كمبيوتر.
import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/testing.dart';
import 'package:image_picker/image_picker.dart';
import 'package:spkt_core/spkt_core.dart';
import 'package:supermarket_cashier_mobile/screens/invoice_search_screen.dart';
import 'package:supermarket_cashier_mobile/screens/orders_screen.dart';
import 'package:supermarket_cashier_mobile/screens/partner_screen.dart';
import 'package:supermarket_cashier_mobile/screens/payment_change_screen.dart';
import 'package:supermarket_cashier_mobile/screens/upload_screen.dart';
import 'package:supermarket_cashier_mobile/screens/void_screen.dart';
import 'package:supermarket_cashier_mobile/src/cashier_store.dart';
import 'package:supermarket_cashier_mobile/src/models.dart';

import 'fake_server.dart';

const _sizes = [(Size(360, 740), 1.3), (Size(1366, 768), 1.0)];

/// FakeServer بيقرا كل POST كـJSON، والرفع multipart.
class _UploadClient {
  final bool Function() failing;
  final asked = <(Uri, String?, List<int>)>[];
  _UploadClient(this.failing);
  late final client = MockClient((r) async {
    asked.add((r.url, r.headers['Content-Type'], r.bodyBytes));
    return failing() ? reply({'detail': 'السيرفر وقع'}, 500) : reply({'id': 'd1'}, 201);
  });
}

void main() {
  late FakeServer server;
  setUpAll(() async {
    for (final weight in ['Regular', 'Bold']) {
      final loader = FontLoader('packages/spkt_core/NotoSansArabic')..addFont(rootBundle.load('packages/spkt_core/assets/fonts/NotoSansArabic-$weight.ttf'));
      await loader.load();
    }
  });
  setUp(() {
    freshDevice();
    server = FakeServer();
  });

  Future<void> settle(WidgetTester t) async {
    for (var i = 0; i < 8; i++) {
      await t.pump(const Duration(milliseconds: 60));
    }
  }

  Future<CashierStore> mount(WidgetTester t, Widget Function(CashierStore) screen, (Size, double) size) async {
    t.view
      ..physicalSize = size.$1
      ..devicePixelRatio = 1;
    t.platformDispatcher.textScaleFactorTestValue = size.$2;
    addTearDown(t.view.reset);
    addTearDown(t.platformDispatcher.clearTextScaleFactorTestValue);
    final store = CashierStore(await signedInClient(server.client))..paymentMethods = [PaymentMethod('cash', 'Cash'), PaymentMethod('visa', 'Visa')];
    await t.pumpWidget(SpktApp(title: 'x', home: Scaffold(body: screen(store))));
    await settle(t);
    return store;
  }

  Future<void> tap(WidgetTester t, Object target) async {
    final f = target is Finder ? target : find.byKey(Key('$target'));
    await t.ensureVisible(f);
    await t.pump();
    await t.tap(f);
    await settle(t);
  }

  Future<void> type(WidgetTester t, String key, String text) async {
    await t.ensureVisible(find.byKey(Key(key)));
    await t.enterText(find.byKey(Key(key)), text);
    await t.pump();
  }

  Map<String, dynamic> row(String id, {String status = 'مكتملة'}) => {
        'id': id, 'invoiceNumber': 'SI-$id', 'statusTitle': status, 'totalAmount': 1234.5, 'totalReturnedAmount': 0, 'createdAtUtc': '2026-12-25T08:00:07', //
        'customerName': 'زبون اسمه طويل كتير كتير كتير', 'customerPhone': '0791234567', 'cashierName': 'كاشير',
      };
  Map<String, dynamic> detail(String id, {String status = 'مكتملة'}) => {
        ...row(id, status: status), //
        'items': [{'productName': 'لبن اسمه طويل كتير كتير لازم ما يخرب الشاشة', 'quantity': 1.5, 'unitPriceSnapshot': 823, 'lineTotal': 1234.5}],
      };

  for (final size in _sizes) {
    final w = size.$1.width.toInt();

    testWidgets('إلغاء $w: بحث، سبب، تأكيد، وجسم الطلب', (t) async {
      server.extra['/sales/7/void'] = (_) => reply({'invoiceNumber': 'SI-7', 'stockMovementsReversed': 1, 'paymentsReversed': 1, 'cashReturnedToDrawer': 1234.5});
      server.extra['/sales/7'] = (_) => reply(detail('7'));
      server.extra['/sales'] = (_) => reply({'items': [row('7')], 'totalCount': 1});
      await mount(t, (s) => VoidScreen(store: s), size);
      expect(server.bodies, isEmpty);
      await type(t, 'voidSearch', 'SI-7');
      await tap(t, find.byTooltip('ابحث'));
      await tap(t, find.byType(InvoiceTile));
      expect(find.text('لبن اسمه طويل كتير كتير لازم ما يخرب الشاشة'), findsOneWidget);
      await tap(t, find.text('الزبون ألغى الشراء'));
      await type(t, 'voidNotes', ' غيّر رأيه ');
      await tap(t, 'submitVoid');
      expect(server.bodies['/sales/7/void'], isNull, reason: 'ولا إشي قبل التأكيد');
      await tap(t, 'confirmVoid');
      expect(server.bodies['/sales/7/void'], [{'reason': 'CustomerCancelled', 'notes': 'غيّر رأيه'}]);
      expect(find.textContaining('رجّع للزبون من الدرج: 1,234.500'), findsOneWidget);
      expect(t.takeException(), isNull);
    });

    testWidgets('بحث بالوقت $w: الدقيقة كاملة، والتفاصيل، والصنف اللي ما انضرب', (t) async {
      final asked = <Uri>[];
      server.onRequest = (r) => asked.add(r.url);
      server.extra['/sales/7'] = (_) => reply(detail('7'));
      server.extra['/sales'] = (r) => reply(r.url.queryParameters['productSearch'] == null ? {'items': [row('8'), row('7')], 'totalCount': 250} : {'items': [], 'totalCount': 0});
      await mount(t, (s) => InvoiceSearchScreen(store: s), size);
      expect(asked, isEmpty);
      await type(t, 'fromTime', '14:25');
      await type(t, 'toTime', '١٤:٤٠');
      await tap(t, 'searchInvoices');
      final q = asked.last.queryParameters;
      expect(DateTime.parse(q['toUtc']!).difference(DateTime.parse(q['fromUtc']!)), const Duration(minutes: 15, seconds: 59, milliseconds: 999));
      expect(q['branchId'], 'b1');
      expect(find.textContaining('250 فاتورة'), findsOneWidget);
      await tap(t, find.text('SI-7'));
      expect(find.text('لبن اسمه طويل كتير كتير لازم ما يخرب الشاشة'), findsOneWidget);
      if (w < 820) await tap(t, find.text('رجوع للقائمة'));
      await type(t, 'productFilter', 'حليب');
      await tap(t, 'searchInvoices');
      expect(find.textContaining('الصنف ما انضرب بهالوقت'), findsOneWidget);
      for (final (from, to, message) in const [('25:00', '14:00', 'ساعة:دقيقة'), ('15:00', '14:00', 'قبل وقت')]) {
        final before = asked.length;
        await type(t, 'fromTime', from);
        await type(t, 'toTime', to);
        await tap(t, 'searchInvoices');
        expect(find.textContaining(message), findsOneWidget);
        expect(asked, hasLength(before));
      }
      expect(t.takeException(), isNull);
    });

    testWidgets('تغيير الدفع $w: من كاش بدّه رقم عملية، ونفس المفتاح بعد فشل، والمعكوس بلا رقم', (t) async {
      final asked = <Uri>[];
      var fail = true, method = 'Cash';
      server.onRequest = (r) => asked.add(r.url);
      server.extra['/sales/i1/payments/p1/change-method'] =
          (_) => fail ? reply({'detail': 'السيرفر وقع'}, 500) : reply({'paymentId': 'p2', 'invoiceNumber': 'SI-9', 'fromMethod': 'كاش', 'toMethod': 'فيزا', 'amount': 4.5, 'wasReplay': false});
      server.extra['/sales/i1'] = (_) => reply({
            'id': 'i1', 'invoiceNumber': 'SI-9', 'statusTitle': 'مكتملة', 'totalAmount': 4.5, 'totalReturnedAmount': 0, 'createdAtUtc': '2026-12-25T09:00:00', //
            'items': [{'productName': 'لبن', 'quantity': 1, 'unitPriceSnapshot': 4.5, 'lineTotal': 4.5}],
            'payments': [{'id': 'p1', 'paymentMethodId': method == 'Cash' ? 'cash' : 'visa', 'paymentMethodName': method, 'amount': 4.5, 'externalReference': null}],
          });
      server.extra['/sales'] = (_) => reply({'items': [{'id': 'i1', 'invoiceNumber': 'SI-9', 'statusTitle': 'مكتملة', 'totalAmount': 4.5, 'createdAtUtc': '2026-12-25T09:00:00'}], 'totalCount': 1});
      await mount(t, (s) => PaymentChangeScreen(store: s), size);
      expect(asked.last.queryParameters, containsPair('cashierUserId', 'u1'));
      expect(asked.last.queryParameters, containsPair('sortDirection', 'desc'));
      Future<void> tap(Key key) async {
        await t.ensureVisible(find.byKey(key));
        await t.pump();
        await t.tap(find.byKey(key));
        await settle(t);
      }

      List<dynamic> sent() => server.bodies['/sales/i1/payments/p1/change-method'] ?? const [];
      await t.tap(find.text('SI-9').first);
      await settle(t);
      expect(find.byKey(const Key('to-cash')), findsNothing, reason: 'هي أصلًا كاش');
      await tap(const Key('to-visa'));
      await tap(const Key('submitChange'));
      expect(sent(), isEmpty, reason: 'بلا رقم عملية ما بينبعت');
      await t.enterText(find.byKey(const Key('changeReference')), ' 7788 ');
      await tap(const Key('submitChange'));
      fail = false;
      await tap(const Key('submitChange'));
      expect(sent(), hasLength(2));
      expect(sent()[0]['clientRequestId'], sent()[1]['clientRequestId']);
      expect((sent()[1]['paymentMethodId'], sent()[1]['externalReference']), ('visa', '7788'));
      expect(find.textContaining('صارت فيزا بدل كاش'), findsOneWidget);

      method = 'Visa';
      await t.tap(find.text('SI-9').first);
      await settle(t);
      await tap(const Key('to-cash'));
      expect(find.byKey(const Key('changeReference')), findsNothing);
      await tap(const Key('submitChange'));
      expect((sent()[2]['paymentMethodId'], sent()[2]['externalReference']), ('cash', null));
      expect(sent()[2]['clientRequestId'], isNot(sent()[1]['clientRequestId']));
      expect(t.takeException(), isNull);
    });

    testWidgets('طلب زبون $w: قبول، تجهيز، والسعر لو تغيّر بيوقف القبض، وبعدها فاتورة', (t) async {
      var status = 1, total = 12.5, coupon = 2.0, rejectAccept = false;
      Map<String, dynamic> row() => {'id': 'o1', 'customerName': 'أبو علي', 'customerPhone': '0791234567', 'status': status, 'itemCount': 2, 'createdAtUtc': '2026-12-25T09:50:00', 'estimatedTotal': total, 'estimatedCouponDiscount': coupon, 'driverName': null};
      server.extra['/orders/drivers'] = (_) => reply([{'id': 'd1', 'fullName': 'سائق'}]);
      server.extra['/orders/o1/accept'] = (_) {
        status = 2;
        return rejectAccept ? reply({'detail': 'حالته تغيّرت'}, 409) : reply(null, 204);
      };
      server.extra['/orders/o1/complete'] = (_) {
        status = 3;
        return reply({'saleInvoiceId': 's', 'invoiceNumber': 'SI-5', 'totalAmount': total - coupon}, 201);
      };
      server.extra['/orders/o1'] = (_) => reply({
            ...row(), 'couponDiscount': coupon, 'deliveryNote': 'الطابق الثاني', 'deliveryLatitude': 31.95, 'deliveryLongitude': 35.91, 'rejectionReason': null, //
            'items': [
              {'productName': 'زيت زيتون بلدي اسمه طويل', 'unitName': 'حبة', 'quantity': 1, 'estimatedUnitPrice': 8.5},
              {'productName': 'خبز', 'unitName': 'ربطة', 'quantity': 4, 'estimatedUnitPrice': 1},
            ],
          });
      server.extra['/orders'] = (_) => reply({'items': [if (status < 3) row()], 'totalCount': 1});
      late CashierStore store;
      await mount(t, (s) => ListenableBuilder(listenable: store = s, builder: (_, __) => OrdersScreen(store: s)), size);
      await store.refreshOrders();
      await settle(t);
      Future<void> tap(Key key) async {
        await t.ensureVisible(find.byKey(key));
        await t.pump();
        await t.tap(find.byKey(key));
        await settle(t);
      }

      expect(find.text('10.500'), findsOneWidget, reason: 'بعد الكوبون');
      await tap(const Key('order-o1'));
      expect(find.byKey(const Key('deliverOrder')), findsNothing, reason: 'لازم ينقبل أول');
      rejectAccept = true; // كاشير تاني قبله بنفس اللحظة
      await tap(const Key('acceptOrder'));
      expect(find.byKey(const Key('acceptOrder')), findsNothing);
      await tap(const Key('pack-0'));
      expect(find.text('1 / 2'), findsOneWidget);

      total = 13; // السعر تغيّر وهو عم يجهّز
      await tap(const Key('deliverOrder'));
      await tap(const Key('confirmDeliver'));
      expect(server.bodies['/orders/o1/complete'], isNull);
      expect(find.textContaining('المبلغ تغيّر من 10.500 لـ11.000'), findsOneWidget);
      await tap(const Key('deliverOrder'));
      await tap(const Key('confirmDeliver'));
      final sent = server.bodies['/orders/o1/complete']!.single;
      expect((sent['payments'][0]['paymentMethodId'], sent['payments'][0]['amount']), ('cash', 11));
      expect(find.textContaining('SI-5'), findsOneWidget);
      expect(store.orders, isEmpty);
      expect(t.takeException(), isNull);
    });

    testWidgets('طلب مع السائق $w: الفكة، نفس المفتاح بعد فشل، رجوع، نقص، وسداد', (t) async {
      Map<String, dynamic>? delivery;
      var status = 2, failDispatch = true, shortages = <dynamic>[];
      Map<String, dynamic> row() => {'id': 'o1', 'customerName': 'أبو علي', 'status': status, 'itemCount': 1, 'createdAtUtc': '2026-12-25T09:50:00', 'estimatedTotal': 20, 'estimatedCouponDiscount': 0, 'driverName': delivery?['driverName'], 'delivery': delivery};
      server.extra['/orders/driver-shortages/x/repay'] = (_) {
        shortages = [];
        return reply(null, 204);
      };
      server.extra['/orders/driver-shortages'] = (_) => reply(shortages);
      server.extra['/orders/drivers'] = (_) => reply([{'id': 'd1', 'fullName': 'خالد السائق اللي اسمه طويل'}]);
      server.extra['/orders/o1/dispatch'] = (_) {
        if (failDispatch) return reply({'detail': 'السيرفر وقع'}, 500);
        delivery = {'driverName': 'خالد', 'changeFloat': 10, 'amountDue': 20, 'dispatchedAtUtc': '2026-12-25T09:55:00', 'reportedAtUtc': null, 'reportedPaymentMethodId': null};
        return reply(delivery);
      };
      server.extra['/orders/o1/return-delivery'] = (_) {
        delivery = null;
        return reply({'shortage': 0, 'wasReplay': false});
      };
      server.extra['/orders/o1/complete'] = (_) {
        status = 3;
        shortages = [{'deliveryId': 'x', 'driverName': 'خالد', 'customerName': 'أبو علي', 'shortage': 5, 'remaining': 5}];
        return reply({'saleInvoiceId': 's', 'invoiceNumber': 'SI-5', 'totalAmount': 20}, 201);
      };
      server.extra['/orders/o1'] = (_) => reply({...row(), 'couponDiscount': 0, 'items': [{'productName': 'زيت', 'unitName': 'حبة', 'quantity': 2, 'estimatedUnitPrice': 10}]});
      server.extra['/orders'] = (_) => reply({'items': [if (status < 3) row()], 'totalCount': 1});
      late CashierStore store;
      await mount(t, (s) => ListenableBuilder(listenable: store = s, builder: (_, __) => OrdersScreen(store: s)), size);
      await store.refreshOrders();
      await settle(t);
      Future<void> tap(Key key) async {
        await t.ensureVisible(find.byKey(key));
        await t.pump();
        await t.tap(find.byKey(key));
        await settle(t);
      }

      Future<void> dispatch() async {
        await tap(const Key('dispatchOrder'));
        await tap(const Key('driver-d1'));
        await t.enterText(find.byKey(const Key('changeFloat')), '10');
        await tap(const Key('confirmDispatch'));
      }

      await tap(const Key('order-o1'));
      await tap(const Key('dispatchOrder'));
      await tap(const Key('confirmDispatch'));
      expect(find.text('اختار السائق أو اكتب اسمه.'), findsOneWidget);
      await t.tap(find.text('رجوع'));
      await settle(t);
      await dispatch();
      failDispatch = false;
      await dispatch();
      final sent = server.bodies['/orders/o1/dispatch']!;
      expect(sent[0], sent[1], reason: 'نفس المفتاح');
      expect((sent[1]['driverId'], sent[1]['driverName'], sent[1]['changeFloat']), ('d1', null, 10));
      expect(find.byKey(const Key('rejectOrder')), findsNothing);
      expect(find.text('استلمت من السائق 30.000'), findsOneWidget);

      await tap(const Key('returnDelivery'));
      await tap(const Key('confirmCash'));
      expect(server.bodies['/orders/o1/return-delivery'], [{'receivedCash': 10}]);
      await dispatch();
      expect(server.bodies['/orders/o1/dispatch']![2]['clientRequestId'], isNot(sent[1]['clientRequestId']), reason: 'طلعة جديدة');

      await tap(const Key('pay-visa'));
      expect(find.text('استلمت من السائق 10.000'), findsOneWidget);
      await tap(const Key('pay-cash'));
      await tap(const Key('deliverOrder'));
      await t.enterText(find.byKey(const Key('receivedCash')), '31');
      await tap(const Key('confirmCash'));
      expect(server.bodies['/orders/o1/complete'], isNull, reason: 'أكثر من المطلوب');
      await t.enterText(find.byKey(const Key('receivedCash')), '25');
      await settle(t);
      expect(find.textContaining('ناقص 5.000'), findsOneWidget);
      await tap(const Key('confirmCash'));
      final done = server.bodies['/orders/o1/complete']!.single;
      expect((done['receivedCash'], done['payments'][0]['amount']), (25, 20));

      await tap(const Key('repay-x'));
      await tap(const Key('confirmCash'));
      expect(server.bodies['/orders/driver-shortages/x/repay'], [{'amount': 5, 'remaining': 5}]);
      expect(find.byKey(const Key('repay-x')), findsNothing);
      expect(t.takeException(), isNull);
    });

    testWidgets('طلب زبون $w: الرفض بدّه سبب', (t) async {
      server.extra['/orders/o1/reject'] = (_) => reply(null, 204);
      server.extra['/orders/o1'] = (_) => reply({'id': 'o1', 'customerName': 'س', 'status': 1, 'createdAtUtc': '2026-12-25T09:50:00', 'estimatedTotal': 1, 'couponDiscount': 0, 'items': [{'productName': 'خبز', 'unitName': 'حبة', 'quantity': 1, 'estimatedUnitPrice': 1}]});
      server.extra['/orders'] = (_) => reply({'items': [{'id': 'o1', 'customerName': 'س', 'status': 1, 'itemCount': 1, 'createdAtUtc': '2026-12-25T09:50:00', 'estimatedTotal': 1}]});
      late CashierStore store;
      await mount(t, (s) => ListenableBuilder(listenable: store = s, builder: (_, __) => OrdersScreen(store: s)), size);
      await store.refreshOrders();
      await settle(t);
      await t.tap(find.byKey(const Key('order-o1')));
      await settle(t);
      await t.ensureVisible(find.byKey(const Key('rejectOrder')));
      await t.tap(find.byKey(const Key('rejectOrder')));
      await settle(t);
      await t.tap(find.byKey(const Key('confirmReject')));
      await settle(t);
      expect(server.bodies['/orders/o1/reject'], isNull);
      await t.tap(find.text('الأصناف مش متوفرة'));
      await settle(t);
      expect(server.bodies['/orders/o1/reject'], [{'reason': 'الأصناف مش متوفرة'}]);
      expect(t.takeException(), isNull);
    });

    testWidgets('سحب شريك $w: نفس المفتاح بعد فشل، وكلمة السر بتنمسح، ومفتاح جديد بعد النجاح', (t) async {
      var fail = true;
      server.extra['/partner-withdrawals/verification-options'] = (_) => reply({'telegramOtpEnabled': true, 'barcodeEnabled': true, 'otpPartners': [{'partnerId': 'p1', 'fullName': 'أبو أحمد'}]});
      server.extra['/partner-withdrawals/verified'] =
          (_) => fail ? reply({'detail': 'كلمة السر غير صحيحة.'}, 403) : reply({'partnerName': 'أبو أحمد', 'amount': 50.5, 'newBalance': -10.25, 'wasReplay': false});
      await mount(t, (s) => PartnerScreen(store: s), size);
      Future<void> withdraw() async {
        await type(t, 'withdrawalAmount', '50,5');
        await type(t, 'partnerUser', 'ahmad');
        await type(t, 'partnerPassword', 'secret');
        await tap(t, 'submitWithdrawal');
        await tap(t, 'confirmWithdrawal');
      }

      await tap(t, 'startWithdrawal');
      await withdraw();
      expect(find.text('كلمة السر غير صحيحة.'), findsOneWidget);
      expect(t.widget<TextField>(find.byKey(const Key('partnerPassword'))).controller!.text, isEmpty);
      fail = false;
      await withdraw();
      expect(find.text('50.500'), findsOneWidget);
      expect(find.text('-10.250'), findsOneWidget);
      await tap(t, 'startWithdrawal');
      await withdraw();
      final sent = server.bodies['/partner-withdrawals/verified']!;
      expect(sent, hasLength(3));
      expect(sent[0], {
        'branchId': 'b1', 'username': 'ahmad', 'password': 'secret', 'amount': 50.5, 'notes': null, //
        'clientRequestId': sent[1]['clientRequestId'], 'otpChallengeId': null, 'otpCode': null, 'barcode': null,
      });
      expect(sent[2]['clientRequestId'], isNot(sent[1]['clientRequestId']));
      expect(t.takeException(), isNull);
    });

    testWidgets('سحب شريك بكود تلغرام $w: الكود لمبلغه بس', (t) async {
      server.extra['/partner-withdrawals/verification-options'] = (_) => reply({'telegramOtpEnabled': true, 'barcodeEnabled': false, 'otpPartners': [{'partnerId': 'p1', 'fullName': 'أبو أحمد'}]});
      server.extra['/partner-withdrawals/otp'] = (_) => reply({'challengeId': 'ch1'});
      server.extra['/partner-withdrawals/verified'] = (_) => reply({'partnerName': 'أبو أحمد', 'amount': 20, 'newBalance': 0, 'wasReplay': true});
      await mount(t, (s) => PartnerScreen(store: s), size);
      await tap(t, 'startWithdrawal');
      expect(find.text('كرت الشريك'), findsNothing, reason: 'مش مفعّل بالإعدادات');
      await tap(t, find.text('كود تلغرام'));
      await type(t, 'withdrawalAmount', '20');
      await tap(t, 'sendCode');
      expect(server.bodies['/partner-withdrawals/otp'], [{'branchId': 'b1', 'partnerId': 'p1', 'amount': 20}]);
      await type(t, 'otpCode', '١٢٣٤٥٦');
      await type(t, 'withdrawalAmount', '30');
      await tap(t, 'submitWithdrawal');
      expect(find.textContaining('الكود انطلب لسحب 20.000'), findsOneWidget);
      expect(server.bodies['/partner-withdrawals/verified'], isNull);
      await type(t, 'withdrawalAmount', '20');
      await tap(t, 'submitWithdrawal');
      await tap(t, 'confirmWithdrawal');
      final sent = server.bodies['/partner-withdrawals/verified']!.single;
      expect([sent['otpChallengeId'], sent['otpCode'], sent['username']], ['ch1', '123456', null]);
      expect(find.text('مسجّل من المحاولة اللي قبل'), findsOneWidget);
      expect(t.takeException(), isNull);
    });

    testWidgets('رفع فاتورة مورد $w: المحاولة التانية بنفس المفتاح، والمدفوع بينبعت', (t) async {
      var fail = true;
      final png = base64Decode('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==');
      final client = _UploadClient(() => fail);
      t.view
        ..physicalSize = size.$1
        ..devicePixelRatio = 1;
      t.platformDispatcher.textScaleFactorTestValue = size.$2;
      addTearDown(t.view.reset);
      addTearDown(t.platformDispatcher.clearTextScaleFactorTestValue);
      final store = CashierStore(await signedInClient(client.client))..paymentMethods = [PaymentMethod('cash', 'Cash'), PaymentMethod('visa', 'Visa')];
      await t.pumpWidget(SpktApp(title: 'x', home: Scaffold(body: UploadScreen(store: store, pick: (_) async => XFile.fromData(png, name: 'inv.png', path: 'inv.png')))));
      await settle(t);
      expect(t.widget<FilledButton>(find.byKey(const Key('upload'))).onPressed, isNull);
      await t.runAsync(() async {
        await t.tap(find.byKey(const Key('gallery')));
        await Future<void>.delayed(const Duration(milliseconds: 100));
      });
      await settle(t);
      await tap(t, 'paidNow');
      await tap(t, 'upload');
      expect(find.textContaining('اكتب المبلغ'), findsOneWidget);
      expect(client.asked, isEmpty);
      await type(t, 'paidAmount', '12,750');
      await tap(t, find.text('فيزا'));
      await tap(t, 'upload');
      expect(find.textContaining('السيرفر وقع\nالصورة لسا موجودة'), findsOneWidget);
      fail = false;
      await tap(t, 'upload');
      expect(find.textContaining('12.750 د.أ طالع من الصندوق'), findsOneWidget);
      expect(client.asked, hasLength(2));
      final (url, type_, body) = client.asked.last;
      expect(url.queryParameters, {'branchId': 'b1', 'clientRequestId': client.asked.first.$1.queryParameters['clientRequestId'], 'paidNowAmount': '12.75', 'paidNowPaymentMethodId': 'visa'});
      expect(type_, startsWith('multipart/form-data; boundary='));
      expect(latin1.decode(body), allOf(contains('name="file"; filename="inv.png"'), contains('Content-Type: image/png'), contains(latin1.decode(png))));
      expect(t.takeException(), isNull);
    });
  }

  testWidgets('بلا نت: كل شاشة بتفتح بلا ولا طلب، وبتقول السبب لما تجرّب', (t) async {
    server.offline = true;
    var calls = 0;
    server.onRequest = (_) => calls++;
    for (final (screen, button) in <(Widget Function(CashierStore), String)>[
      ((s) => PartnerScreen(store: s), 'startWithdrawal'),
      ((s) => InvoiceSearchScreen(store: s), 'searchInvoices'),
    ]) {
      final before = calls;
      await mount(t, screen, _sizes.first);
      expect(calls, before);
      await tap(t, button);
      expect(find.textContaining('ما قدرنا نوصل للسيرفر'), findsOneWidget);
      await t.pumpWidget(const SizedBox());
    }
  });
}
