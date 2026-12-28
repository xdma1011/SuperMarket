import 'dart:convert';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:shared_preferences_platform_interface/in_memory_shared_preferences_async.dart';
import 'package:shared_preferences_platform_interface/shared_preferences_async_platform_interface.dart';
import 'package:spkt_core/spkt_core.dart';
import 'package:supermarket_admin_mobile/alert_watch.dart';

void main() {
  var alerts = <Map<String, Object>>[];
  var offline = false;
  final shown = <(String, String)>[];

  Map<String, Object> alert(String id) => {'id': id, 'title': 'عجز $id', 'message': 'تفاصيل $id'};
  Future<void> check() => AlertWatch.check(
      ApiClient(
          appType: 'Admin',
          clientName: 'AdminMobile',
          httpClient: MockClient((r) async {
            if (offline) throw http.ClientException('no network');
            expect(r.url.queryParameters, containsPair('severity', 'Critical'));
            expect(r.url.queryParameters, containsPair('unreadOnly', 'true'));
            return http.Response.bytes(utf8.encode(jsonEncode({'items': alerts})), 200);
          })),
      DeviceStore(),
      (title, body) async => shown.add((title, body)));

  setUp(() {
    alerts = [];
    offline = false;
    shown.clear();
    SharedPreferencesAsyncPlatform.instance = InMemorySharedPreferencesAsync.withData({'server': 'http://localhost:5000/api/v1'});
    FlutterSecureStorage.setMockInitialValues({'session': jsonEncode({'accessToken': 't', 'refreshToken': 'r', 'userId': 'u', 'fullName': 'م', 'branchId': 'b1'})});
  });

  test('كل تنبيه خطير مرة وحدة، وكذا واحد سوا = تنبيه واحد', () async {
    await check();
    expect(shown, isEmpty);
    alerts = [alert('1')];
    await check();
    await check();
    expect(shown, [('🔴 عجز 1', 'تفاصيل 1')]);
    alerts = [for (var i = 1; i <= 9; i++) alert('$i')];
    await check();
    expect(shown.last.$1, '🔴 8 تنبيهات خطيرة');
    expect(shown.last.$2, contains('و2 غيرهم'));
  });

  test('السيرفر مش واصل: ما بيضيع، واللي انعرض بالتطبيق ما بينعاد، وبلا دخول ما في طلب', () async {
    alerts = [alert('1'), alert('2')];
    offline = true;
    await expectLater(check(), throwsA(isA<ApiException>()));
    offline = false;
    await AlertWatch.markSeen(['1']);
    await check();
    expect(shown, [('🔴 عجز 2', 'تفاصيل 2')]);

    FlutterSecureStorage.setMockInitialValues({});
    alerts = [alert('3')];
    await check();
    expect(shown, hasLength(1));
  });
}
