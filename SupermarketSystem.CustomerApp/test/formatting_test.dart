import 'package:flutter_test/flutter_test.dart';
import 'package:supermarket_customer_app/config/api_config.dart';
import 'package:supermarket_customer_app/models/order.dart';
import 'package:supermarket_customer_app/utils/formatting.dart';

void main() {
  test('كل صيغ الموبايل الأردني بتصير 07XXXXXXXX', () {
    for (final raw in ['0791234567', '791234567', '962791234567', '+962 79 123 4567', '00962791234567', '٠٧٩١٢٣٤٥٦٧', '9620791234567']) {
      expect(jordanMobile(raw), '0791234567', reason: raw);
    }
  });

  test('رقم غلط بينرفض قبل ما ينبعت للسيرفر', () {
    for (final raw in ['', '079123456', '07912345678', '0612345678', 'abc', '966791234567']) {
      expect(jordanMobile(raw), isNull, reason: raw);
    }
  });

  test('الكمية بلا أصفار زايدة والوزن ما بيتقرّب', () {
    expect(formatQuantity(2), '2');
    expect(formatQuantity(1.25), '1.25');
    expect(formatQuantity(10), '10');
    expect(formatQuantity(0.375), '0.375');
  });

  test('رابط الصورة النسبي بينربط بعنوان السيرفر', () {
    expect(ApiConfig.absoluteUrl('/uploads/a.jpg'), '${Uri.parse(ApiConfig.baseUrl).origin}/uploads/a.jpg');
    expect(ApiConfig.absoluteUrl('https://cdn.example.com/a.jpg'), 'https://cdn.example.com/a.jpg');
  });

  test('إجمالي الطلب = الأصناف ناقص خصم الكوبون، وما بينزل عن صفر', () {
    Map<String, dynamic> json(double discount) => {
          'id': 'x',
          'status': 1,
          'items': [
            {'productId': 'p', 'productName': 'حليب', 'unitName': 'حبة', 'quantity': 3, 'estimatedUnitPrice': 1.25},
          ],
          'createdAtUtc': '2026-12-23T10:00:00Z',
          'couponCode': 'SAVE',
          'couponDiscount': discount,
        };
    expect(OrderDetail.fromJson(json(0.75)).total, closeTo(3, 0.0001));
    expect(OrderDetail.fromJson(json(9)).total, 0);
  });
}
