import 'package:flutter_test/flutter_test.dart';
import 'package:spkt_core/spkt_core.dart';

void main() {
  test('كل طرق الكتابة بتوصل لنفس العنوان', () {
    for (final s in ['192.168.1.20', ' 192.168.1.20 ', '١٩٢.١٦٨.١.٢٠', '192.168.1.20:5000', '192.168.1.20/', 'http://192.168.1.20:5000/api/v1/', 'http://192.168.1.20:5000/swagger/index.html', '\u2066192.168.1.20\u2069']) {
      expect(parseServerAddress(s), 'http://192.168.1.20:5000/api/v1', reason: s);
    }
  });
  test('الإنترنت https دايمًا', () {
    expect(parseServerAddress('shop.example.com'), 'https://shop.example.com/api/v1');
    expect(parseServerAddress('https://shop.example.com/market/api/v1'), 'https://shop.example.com/market/api/v1');
    // أسماء وعناوين شكلها داخلي بس هي إنترنت
    for (final s in ['http://shop.example.com', 'http://8.8.8.8', 'http://10.evil.com', 'http://192.168.1.20.evil.com', 'http://172.32.0.1', 'http://192.169.1.1']) {
      expect(() => parseServerAddress(s), throwsA(isA<FormatException>().having((e) => e.message, 'message', contains('https'))), reason: s);
    }
  });
  test('شبكة المحل: منفذ مكتوب، اسم كمبيوتر، VPN', () {
    expect(parseServerAddress('192.168.1.20:80'), 'http://192.168.1.20/api/v1');
    expect(parseServerAddress('10.0.0.5:8080'), 'http://10.0.0.5:8080/api/v1');
    expect(parseServerAddress('SHOP-PC'), 'http://shop-pc:5000/api/v1');
    expect(parseServerAddress('localhost'), 'http://localhost:5000/api/v1');
    expect(parseServerAddress('100.101.1.2'), 'http://100.101.1.2:5000/api/v1');
    expect(parseServerAddress('https://192.168.1.20:5001'), 'https://192.168.1.20:5001/api/v1');
  });
  test('غلط = رسالة، مش كراش', () {
    for (final s in ['', '   ', '192.168.1', '300.1.1.1', '192.168.1.20:abc', '192.168.1.20:99999', 'ftp://192.168.1.20', 'http://', 'http://a@192.168.1.20', 'مرحبا', 'a..b', '[::1', '-x']) {
      expect(() => parseServerAddress(s), throwsFormatException, reason: s);
    }
  });
}
