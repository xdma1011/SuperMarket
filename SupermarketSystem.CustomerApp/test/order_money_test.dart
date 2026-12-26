import 'dart:convert';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:supermarket_customer_app/models/cart_item.dart';
import 'package:supermarket_customer_app/models/order.dart';
import 'package:supermarket_customer_app/models/product.dart';
import 'package:supermarket_customer_app/providers/cart_provider.dart';
import 'package:supermarket_customer_app/services/order_service.dart';
import 'package:supermarket_customer_app/utils/formatting.dart';
import 'package:supermarket_customer_app/utils/order_request_id.dart';

Product _product(String id, double price) =>
    Product(id: id, name: id, categoryName: '-', price: price, baseUnitId: 'u-$id', baseUnitName: 'كيلو');

OrderDetail _order({double? estimatedTotal, double coupon = 0}) => OrderDetail.fromJson({
      'id': 'x',
      'status': 1,
      'items': [
        {'productId': 'p', 'productName': 'فول', 'unitName': 'حبة', 'quantity': 3, 'estimatedUnitPrice': 0.5},
        {'productId': 'q', 'productName': 'جبنة', 'unitName': 'كيلو', 'quantity': 0.333, 'estimatedUnitPrice': 1.337},
      ],
      'createdAtUtc': '2026-12-23T10:00:00Z',
      if (coupon > 0) 'couponCode': 'SAVE',
      'couponDiscount': coupon,
      if (estimatedTotal != null) 'estimatedTotal': estimatedTotal,
    });

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  test('التقريب لأقرب فلس والنص لفوق، زي السيرفر', () {
    expect(roundMoney(0.445221), 0.445);
    expect(roundMoney(0.0005), 0.001);
    expect(roundMoney(1.0005), 1.001);
    expect(roundMoney(2.6745), 2.675);
    expect(roundMoney(0.0004), 0);
    expect(roundMoney(-1.0005), -1.001);
  });

  test('السلة: كل سطر بيتقرّب لحاله والمجموع مجموع الأسطر المعروضة', () {
    final cart = CartProvider()
      ..add(_product('a', 1.337), quantity: 0.333)
      ..add(_product('b', 1.337), quantity: 0.333);
    expect(cart.items.first.estimatedLineTotal, 0.445);
    expect(cart.estimatedTotal, 0.89);
  });

  test('تفاصيل الطلب: مجموع السيرفر بعد العرض بيبين توفير، والكوبون بينخصم بعده', () {
    final order = _order(estimatedTotal: 1.445, coupon: 0.145);
    expect(order.linesTotal, 1.945);
    expect(order.offersSaving, 0.5);
    expect(order.total, 1.3);
  });

  test('سيرفر قديم بلا estimatedTotal: مجموع الأسطر وبلا توفير', () {
    final order = _order();
    expect(order.subtotal, 1.945);
    expect(order.offersSaving, 0);
    expect(order.total, 1.945);
  });

  test('GUID صحيح وما بيتكرر', () {
    final ids = List.generate(500, (_) => newGuid());
    expect(ids.toSet().length, 500);
    final v4 = RegExp(r'^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$');
    expect(ids.every(v4.hasMatch), isTrue);
  });

  test('إعادة نفس الطلب بنفس الرقم؛ تغيير أو نجاح = رقم جديد', () async {
    FlutterSecureStorage.setMockInitialValues({'customer_access_token': 't', 'customer_id': 'c1'});
    final sent = <String>[];
    var fail = true;
    // الطلب بيوصل السيرفر والرد بيضيع.
    final client = MockClient((r) async {
      sent.add((jsonDecode(r.body) as Map<String, dynamic>)['clientRequestId'] as String);
      if (fail) throw http.ClientException('انقطع النت');
      return http.Response(jsonEncode({'orderId': 'o1'}), 201, headers: {'content-type': 'application/json'});
    });

    Future<void> send(double quantity, {String customer = 'c1'}) => http.runWithClient(
          () => OrderService.instance.placeOrder(
              customerId: customer, branchId: 'b1', items: [CartItem(product: _product('a', 1), quantity: quantity)]),
          () => client,
        );

    await expectLater(send(1), throwsA(anything));
    await expectLater(send(1), throwsA(anything));
    expect(sent[1], sent[0], reason: 'نفس الطلب');
    await expectLater(send(2), throwsA(anything));
    expect(sent[2], isNot(sent[0]), reason: 'تغيّرت الكمية');
    await expectLater(send(2, customer: 'c2'), throwsA(anything));
    expect(sent[3], isNot(sent[2]), reason: 'زبون تاني');
    fail = false;
    await send(2, customer: 'c2');
    expect(sent[4], sent[3]);
    await send(2, customer: 'c2');
    expect(sent[5], isNot(sent[4]), reason: 'بعد النجاح طلب جديد');
  });
}
