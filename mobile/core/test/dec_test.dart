import 'package:flutter_test/flutter_test.dart';
import 'package:spkt_core/spkt_core.dart';

void main() {
  Dec d(String s) => Dec.parse(s);
  test('التقريب: النص بعيد عن الصفر زي السيرفر', () {
    expect(d('1.0005').round(3).toString(), '1.001');
    expect(d('-1.0005').round(3).toString(), '-1.001');
    expect(d('2.67449999').round(3), d('2.674'));
    expect(Dec.mulDivRound(d('10'), d('1'), d('3'), 3).toFixed(3), '3.333');
    expect(Dec.mulDivRound(d('0.001'), d('1'), d('2'), 3).toFixed(3), '0.001');
  });
  test('الحساب دقيق: 0.1 + 0.2 = 0.3', () {
    expect(d('0.1') + d('0.2'), d('0.3'));
    expect((d('1.337') * d('3')).toString(), '4.011');
    expect(d('7').floorDiv(d('3')), d('2'));
    expect(d('2.5').floorDiv(d('0.5')), d('5'));
  });
  test('قراءة اللي بيكتبه الكاشير', () {
    expect(Dec.tryParseInput('150,500'), d('150.5'));
    expect(Dec.tryParseInput('١٢٫٥'), d('12.5'));
    for (final bad in ['', '.', 'abc', '1,500.250', '1e5', '-']) {
      expect(Dec.tryParseInput(bad), isNull, reason: bad);
    }
  });
  test('JSON رايح جاي بنفس الرقم', () {
    for (final s in ['0', '0.001', '1234567.891', '99999999999.999', '0.0001', '12.5', '-3.25']) {
      expect(Dec.json(d(s).toJson()), d(s), reason: s);
    }
    expect(Dec.json(1e-7), d('0.0000001'));
    expect(Dec.json(100.0).toString(), '100');
  });
  test('العرض', () {
    expect(d('1234567.5').money, '1,234,567.500');
    expect(d('-99').money, '-99.000');
    expect(d('0.02').money, '0.020');
  });
}
