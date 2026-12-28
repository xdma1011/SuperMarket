import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:shared_preferences_platform_interface/in_memory_shared_preferences_async.dart';
import 'package:shared_preferences_platform_interface/shared_preferences_async_platform_interface.dart';
import 'package:spkt_core/spkt_core.dart';

class _Finger extends FingerprintReader {
  bool exists = true, answer = true;
  int asked = 0;
  @override
  Future<bool> available() async => exists;
  @override
  Future<bool> ask(String reason) async {
    asked++;
    return answer;
  }
}

void main() {
  late _Finger finger;
  late List<String> calls;
  var refreshStatus = 200, offline = false;

  ApiClient client() => ApiClient(
      appType: 'Admin',
      clientName: 'AdminMobile',
      fingerprint: finger,
      httpClient: MockClient((r) async {
        final p = r.url.path.replaceFirst('/api/v1', ''), body = r.body.isEmpty ? const {} : jsonDecode(r.body) as Map;
        calls.add('$p ${body['refreshToken'] ?? body['username'] ?? ''}'.trim());
        if (offline) throw http.ClientException('no network');
        final (Object reply, int status) = switch (p) {
          '/auth/login' => ({'accessToken': 'a-${body['username']}', 'refreshToken': 'r-${body['username']}', 'userId': 'id-${body['username']}', 'fullName': 'اسم ${body['username']}', 'branchId': 'b'}, 200),
          '/auth/refresh' => ({'accessToken': 'a2', 'refreshToken': 'r2'}, refreshStatus),
          _ => (<String, Object>{}, 200),
        };
        return http.Response.bytes(utf8.encode(jsonEncode(reply)), status);
      }));

  setUp(() async {
    FlutterSecureStorage.setMockInitialValues({});
    SharedPreferencesAsyncPlatform.instance = InMemorySharedPreferencesAsync.empty();
    await DeviceStore().write('server', 'http://192.168.1.20:5000/api/v1');
    finger = _Finger();
    calls = [];
    refreshStatus = 200;
    offline = false;
  });

  Future<ApiClient> enabled() async {
    final api = client();
    await api.restore();
    await api.login('sami', 'x');
    await api.enableFingerprint();
    expect(api.fingerprintOn, isTrue);
    return api;
  }

  test('خروج ثم دخول بالبصمة حتى بعد تسكير التطبيق: بلا كلمة سر، وبتوكن جديد', () async {
    await (await enabled()).logout();
    expect(calls.where((c) => c.startsWith('/auth/logout')), isEmpty);
    final api = client();
    await api.restore();
    expect(api.session, isNull);
    expect(api.canEnterWithFingerprint, isTrue);
    finger.answer = false;
    expect(await api.enterWithFingerprint(), isFalse);
    expect(api.session, isNull, reason: 'لغى البصمة = ما بيدخل');
    finger.answer = true;
    expect(await api.enterWithFingerprint(), isTrue);
    expect((api.session!.userId, api.session!.accessToken), ('id-sami', 'a2'));
    expect(calls.last, '/auth/refresh r-sami');
    final saved = await const FlutterSecureStorage().readAll();
    expect(saved.keys, ['session'], reason: 'الجلسة بمكان واحد بس');
    expect('$saved'.contains('password'), isFalse);
  });

  test('الجلسة انلغت من السيرفر (طرد أو تغيير كلمة السر): البصمة ما بتدخّل', () async {
    final api = await enabled();
    await api.logout();
    refreshStatus = 401;
    await expectLater(api.enterWithFingerprint(), throwsA(isA<ApiException>()));
    expect(api.session, isNull);
    expect(api.canEnterWithFingerprint, isFalse);
    await api.login('sami', 'new');
    expect(api.fingerprintOn, isTrue, reason: 'دخول واحد بكلمة السر بيرجّعها');
  });

  test('خطأ بالسيرفر ما بيضيّع البصمة، وبلا نت بيدخل', () async {
    final api = await enabled();
    await api.logout();
    refreshStatus = 500;
    await expectLater(api.enterWithFingerprint(), throwsA(isA<ApiException>()));
    expect(api.canEnterWithFingerprint, isTrue);
    offline = true;
    expect(await api.enterWithFingerprint(), isTrue);
    expect(api.session!.accessToken, 'a-sami');
  });

  test('موظف تاني على نفس الجهاز: خروجه عادي، وبصمة الأول بتضل لصاحبها', () async {
    final api = await enabled();
    await api.logout();
    await api.login('rana', 'x');
    expect(api.fingerprintOn, isFalse);
    await api.logout();
    expect(calls.last, '/auth/logout r-rana');
    await api.enterWithFingerprint();
    expect(api.session!.userId, 'id-sami');
  });

  test('مقفول وحدا تاني دخل بكلمة سره: جلسة صاحب البصمة ما بتضيع ولا بتنفتح لغيره', () async {
    final api = await enabled();
    api.lock();
    expect(api.locked, isTrue);
    await api.login('rana', 'x');
    expect((api.locked, api.session!.userId), (false, 'id-rana'));
    await api.logout();
    await api.enterWithFingerprint();
    expect(api.session!.userId, 'id-sami');
  });

  test('إيقاف البصمة أو تغيير السيرفر بيمسحها', () async {
    final api = await enabled();
    await api.disableFingerprint();
    expect((api.fingerprintOn, api.session != null), (false, true));
    await api.logout();
    expect(calls.last, '/auth/logout r-sami');
    await api.login('sami', 'x');
    await api.enableFingerprint();
    await api.logout();
    await api.useServer('http://10.0.0.5:5000/api/v1');
    expect(api.canEnterWithFingerprint, isFalse);
    expect(await const FlutterSecureStorage().readAll(), isEmpty);
  });

  Widget app(ApiClient api, {Duration? relock = const Duration(minutes: 5)}) => SpktApp(
      title: 'x',
      home: SessionGate(api: api, title: 'x', icon: Icons.abc, relockAfter: relock, builder: (c, s) => Scaffold(body: Text('جوّا ${s.fullName}'))));

  testWidgets('أول دخول بيعرض البصمة مرة وحدة، وبعد التسكير بيطلبها وبيدخل', (t) async {
    await t.pumpWidget(app(client()));
    await t.pumpAndSettle();
    await t.enterText(find.byKey(const Key('username')), 'sami');
    await t.enterText(find.byKey(const Key('password')), 'x');
    await t.tap(find.byKey(const Key('login')));
    await t.pumpAndSettle();
    await t.tap(find.byKey(const Key('enableFingerprint')));
    await t.pumpAndSettle();
    expect(find.text('جوّا اسم sami'), findsOneWidget);
    await t.pumpWidget(const SizedBox());
    finger
      ..answer = false
      ..asked = 0;
    await t.pumpWidget(app(client()));
    await t.pumpAndSettle();
    expect(finger.asked, 1, reason: 'بيطلبها لحاله');
    expect(find.textContaining('جوّا'), findsNothing);
    finger.answer = true;
    await t.tap(find.byKey(const Key('fingerprintLogin')));
    await t.pumpAndSettle();
    expect(find.text('جوّا اسم sami'), findsOneWidget);
  });

  testWidgets('غاب عن التطبيق ورجع: بيقفل، وأي صفحة مفتوحة فوق الرئيسية بتتسكّر', (t) async {
    final api = await t.runAsync(enabled);
    await t.pumpWidget(app(api!, relock: Duration.zero));
    await t.pumpAndSettle();
    Navigator.of(t.element(find.textContaining('جوّا'))).push(MaterialPageRoute<void>(builder: (_) => const Scaffold(body: Text('أرباح'))));
    await t.pumpAndSettle();
    finger.answer = false;
    for (final s in [AppLifecycleState.inactive, AppLifecycleState.hidden, AppLifecycleState.paused, AppLifecycleState.hidden, AppLifecycleState.inactive, AppLifecycleState.resumed]) {
      t.binding.handleAppLifecycleStateChanged(s);
    }
    await t.pumpAndSettle();
    expect(find.text('أرباح'), findsNothing);
    expect(find.textContaining('جوّا'), findsNothing);
    expect(find.byKey(const Key('fingerprintLogin')), findsOneWidget);
  });

  testWidgets('الكاشير (بلا قفل): فتح التطبيق ما بيوقف على بصمة، وجهاز بلا بصمة ما بيعرض إشي', (t) async {
    await t.runAsync(enabled);
    finger.asked = 0;
    await t.pumpWidget(app(client(), relock: null));
    await t.pumpAndSettle();
    expect((find.text('جوّا اسم sami').evaluate().length, finger.asked), (1, 0));
    finger.exists = false;
    final api = client();
    await t.runAsync(() async {
      await api.restore();
      await api.disableFingerprint();
    });
    await t.pumpWidget(SpktApp(title: 'x', home: Scaffold(body: FingerprintSwitch(api: api))));
    await t.pumpAndSettle();
    expect(find.byKey(const Key('fingerprintSwitch')), findsNothing);
  });
}
