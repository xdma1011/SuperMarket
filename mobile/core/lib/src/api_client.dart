import 'dart:async';
import 'dart:convert';
import 'dart:typed_data';

import 'package:flutter/foundation.dart';
import 'package:http/http.dart' as http;

import 'device_store.dart';
import 'fingerprint.dart';

/// فشل طلب برسالة عربية جاهزة. status = 0: ما وصلنا للسيرفر (نت).
class ApiException implements Exception {
  final int status;
  final String message;

  /// كود الخطأ من السيرفر (مثلًا CashClosing.RecountNeeded) - للتصرّف، مش للعرض.
  final String? code;
  const ApiException(this.status, this.message, [this.code]);
  bool get isOffline => status == 0;
  @override
  String toString() => message;
}

class Session {
  final String accessToken, refreshToken, userId, fullName;
  final String? branchId;
  const Session({required this.accessToken, required this.refreshToken, required this.userId, required this.fullName, this.branchId});

  factory Session.fromJson(Map<String, dynamic> j) => Session(
      accessToken: j['accessToken'], refreshToken: j['refreshToken'], userId: j['userId'], fullName: j['fullName'] ?? '', branchId: j['branchId']);

  Map<String, dynamic> toJson() =>
      {'accessToken': accessToken, 'refreshToken': refreshToken, 'userId': userId, 'fullName': fullName, 'branchId': branchId};

  Session withTokens(String access, String refresh) =>
      Session(accessToken: access, refreshToken: refresh, userId: userId, fullName: fullName, branchId: branchId);
}

/// كل طلب للسيرفر بيمر من هون: التوكن، تجديده مرة عند 401، ورسائل الخطأ العربية.
class ApiClient extends ChangeNotifier {
  /// عنوان جاهز وقت البناء (اختياري): `--dart-define=API_BASE_URL=https://عنوان-السيرفر/api/v1`. بلاه التطبيق بيسأل أول مرة.
  static const builtInUrl = String.fromEnvironment('API_BASE_URL');
  static const _serverKey = 'server', _historyKey = 'servers', _fingerprintKey = 'fingerprint';
  static const _timeout = Duration(seconds: 20);
  static const _json = 'application/json; charset=utf-8';

  /// "Cashier" أو "Admin" - نوع الجلسة بالسيرفر.
  final String appType;

  /// اسم التطبيق بترويسة X-Client-App. مش "Cashier": الحد الأدنى للنسخة بالإعدادات بيخص كاشير ويندوز.
  final String clientName;
  final http.Client _http;
  final FingerprintReader fingerprint;
  final _store = SessionStore();

  /// جلسة صاحب البصمة بعد «خروج»: بتستنى بصمته بدل ما تنلغى. كلمة السر نفسها ما بتنحفظ أبدًا.
  final _parkedStore = SessionStore('parkedSession');
  late final _device = DeviceStore();
  String? _baseUrl;
  Session? _session, _parked;
  Map<String, dynamic>? _owner;
  bool _locked = false;
  Future<bool>? _refreshing;

  ApiClient({required this.appType, required this.clientName, this.fingerprint = const FingerprintReader(), http.Client? httpClient}) : _http = httpClient ?? http.Client();

  Session? get session => _session;

  /// في جلسة، بس الشاشة مقفولة لحد ما يحط بصمته.
  bool get locked => _locked;

  /// البصمة مفعّلة للمستخدم الداخل هلق.
  bool get fingerprintOn => _session != null && _owner?['userId'] == _session!.userId;

  /// صاحب البصمة على هالجهاز (واحد بس)، أو null.
  String? get fingerprintName => _owner?['fullName'];
  bool get canEnterWithFingerprint => _owner != null && (_locked || _parked != null);

  /// null = لسا ما انحدّد سيرفر.
  String? get baseUrl => _baseUrl;

  Future<void> restore() async {
    _baseUrl = await _device.read(_serverKey) ?? (builtInUrl.isEmpty ? null : builtInUrl);
    try {
      final saved = await _store.read();
      _session = saved == null ? null : Session.fromJson(saved);
    } catch (_) {
      _session = null; // جلسة تالفة = دخول من جديد
    }
    try {
      final parked = await _parkedStore.read();
      _parked = parked == null ? null : Session.fromJson(parked);
      _owner = await _device.readJson(_fingerprintKey);
    } catch (_) {
      _parked = _owner = null;
    }
    notifyListeners();
  }

  /// بيتأكد إن العنوان سيرفرنا فعلًا قبل ما ينحفظ. الطلب بلا توكن: ما بنعطي جلسة لعنوان لسا ما بنعرفه.
  Future<void> checkServer(String url, {Duration timeout = const Duration(seconds: 8)}) async {
    final http.Response r;
    try {
      r = await _send('GET', '/system/time-settings', const {}, null, null, server: url, timeout: timeout);
    } on ApiException {
      throw const ApiException(0, 'ما في رد من هالعنوان. تأكد إن السيرفر شغّال ومفتوح للشبكة، وإن الجهاز على نفس الواي فاي.');
    }
    Object? body;
    try {
      body = jsonDecode(utf8.decode(r.bodyBytes));
    } catch (_) {}
    if (r.statusCode != 200 || body is! Map || body['serverUtcNow'] == null) {
      throw const ApiException(0, 'هالعنوان بيرد، بس مش سيرفر المحل. تأكد من الرقم والمنفذ.');
    }
  }

  /// سيرفر جديد = جلسة جديدة: توكن السيرفر القديم ما بينبعت لغيره.
  Future<void> useServer(String url) async {
    await _setSession(null);
    await _forgetFingerprint();
    await _device.write(_serverKey, url);
    await _device.writeJson(_historyKey, [url, ...(await servers()).where((s) => s != url)].take(10).toList());
    _baseUrl = url;
    notifyListeners();
  }

  /// السيرفرات اللي شبكنا عليها قبل، الأحدث أول.
  Future<List<String>> servers() async => [...?await _device.readJson(_historyKey) as List?];

  Future<void> forgetServer(String url) async => _device.writeJson(_historyKey, (await servers()).where((s) => s != url).toList());

  Future<void> login(String username, String password) async {
    final j = await _request('POST', '/auth/login',
        body: {'username': username, 'password': password, 'appType': appType, 'deviceInfo': clientName}, authenticated: false);
    final next = Session.fromJson(j), before = _session;
    if (_locked && before != null && before.userId != next.userId) await _park(before);
    _locked = false;
    if (_parked?.userId == next.userId) await _park(null);
    await _setSession(next);
  }

  Future<void> _park(Session? value) async {
    _parked = value;
    value == null ? await _parkedStore.clear() : await _parkedStore.write(value.toJson());
  }

  /// بيقفل الشاشة لصاحب البصمة بس. غيره ما بيتأثر.
  void lock() {
    if (!fingerprintOn || _locked) return;
    _locked = true;
    notifyListeners();
  }

  Future<void> enableFingerprint() async {
    final s = _session;
    if (s == null || !await askFingerprint(fingerprint, 'حط بصمتك عشان تدخل فيها المرة الجاية')) return;
    await disableFingerprint();
    _owner = {'userId': s.userId, 'fullName': s.fullName};
    await _device.writeJson(_fingerprintKey, _owner!);
    notifyListeners();
  }

  /// إيقاف البصمة. جلسة كانت مستنية البصمة بتنلغى بالسيرفر كمان.
  Future<void> disableFingerprint() async {
    final parked = _parked;
    if (_locked) await _setSession(null);
    _locked = false;
    await _forgetFingerprint();
    notifyListeners();
    if (parked != null) await _revoke(parked.refreshToken);
  }

  Future<void> _forgetFingerprint() async {
    _owner = null;
    _locked = false;
    await _device.remove(_fingerprintKey);
    await _park(null);
  }

  /// false = المستخدم لغى. بلا نت بيدخل على جلسته المحفوظة، والسيرفر بيفحصها مع أول طلب.
  Future<bool> enterWithFingerprint() async {
    if (!canEnterWithFingerprint || !await askFingerprint(fingerprint, 'ادخل على حساب $fingerprintName')) return false;
    if (_locked) {
      _locked = false;
      notifyListeners();
      return true;
    }
    var session = _parked!;
    http.Response? r;
    try {
      r = await _send('POST', '/auth/refresh', const {}, {'refreshToken': session.refreshToken}, null);
    } on ApiException {
      r = null;
    }
    if (r != null && const [400, 401, 403].contains(r.statusCode)) {
      await _park(null);
      notifyListeners();
      throw const ApiException(401, 'جلستك انتهت (مر أسبوع، أو تغيّرت كلمة السر). ادخل بكلمة السر مرة وحدة، والبصمة بترجع تشتغل.');
    }
    if (r != null && r.statusCode != 200) throw ApiException(r.statusCode, _errorText(r.statusCode, ''));
    if (r != null) {
      final j = jsonDecode(utf8.decode(r.bodyBytes));
      session = session.withTokens(j['accessToken'], j['refreshToken']);
    }
    await _setSession(session);
    await _park(null);
    return true;
  }

  Future<void> logout() async {
    final current = _session;
    if (current != null) fingerprintOn ? await _park(current) : await _revoke(current.refreshToken);
    await _setSession(null);
  }

  Future<void> _revoke(String refreshToken) async {
    try {
      await _request('POST', '/auth/logout', body: {'refreshToken': refreshToken});
    } on ApiException {
      // بلا نت: الجلسة بتنتهي لحالها بالسيرفر.
    }
  }

  Future<void> _setSession(Session? value) async {
    _session = value;
    value == null ? await _store.clear() : await _store.write(value.toJson());
    notifyListeners();
  }

  Future<dynamic> get(String path, [Map<String, Object?> query = const {}]) => _request('GET', path, query: query);
  Future<dynamic> post(String path, Object? body) => _request('POST', path, body: body);

  /// رفع صورة. القراءة الآلية بالسيرفر بطيئة، فالمهلة أطول.
  Future<dynamic> upload(String path, Map<String, Object?> query, Uint8List bytes, {required String fileName, required String contentType}) {
    const mark = 'spkt-form-7d93b1f0';
    final body = BytesBuilder()
      ..add(utf8.encode('--$mark\r\nContent-Disposition: form-data; name="file"; filename="${fileName.replaceAll(RegExp('["\r\n]'), '_')}"\r\nContent-Type: $contentType\r\n\r\n'))
      ..add(bytes)
      ..add(utf8.encode('\r\n--$mark--\r\n'));
    return _request('POST', path, query: query, body: body.takeBytes(), contentType: 'multipart/form-data; boundary=$mark', timeout: const Duration(minutes: 2));
  }

  Future<dynamic> _request(String method, String path,
      {Map<String, Object?> query = const {}, Object? body, bool authenticated = true, String contentType = _json, Duration timeout = _timeout}) async {
    final used = authenticated ? _session?.accessToken : null;
    var response = await _send(method, path, query, body, used, contentType: contentType, timeout: timeout);
    if (response.statusCode == 401 && used != null && await _refresh(used)) {
      response = await _send(method, path, query, body, _session?.accessToken, contentType: contentType, timeout: timeout);
    }
    final text = utf8.decode(response.bodyBytes, allowMalformed: true);
    if (response.statusCode >= 200 && response.statusCode < 300) return text.isEmpty ? null : jsonDecode(text);
    throw ApiException(response.statusCode, _errorText(response.statusCode, text), _errorCode(text));
  }

  Future<http.Response> _send(String method, String path, Map<String, Object?> query, Object? body, String? token,
      {String? server, String contentType = _json, Duration timeout = _timeout}) async {
    final q = {for (final e in query.entries) if (e.value != null) e.key: '${e.value}'};
    final request = http.Request(method, Uri.parse('${server ?? _baseUrl}$path').replace(queryParameters: q.isEmpty ? null : q))
      ..headers.addAll({
        'X-Client-App': clientName,
        'X-Client-Version': '1.0.0',
        if (token != null) 'Authorization': 'Bearer $token',
        if (body != null) 'Content-Type': contentType,
      });
    if (body != null) request.bodyBytes = body is Uint8List ? body : utf8.encode(body is String ? body : jsonEncode(body));
    try {
      return await _http.send(request).then(http.Response.fromStream).timeout(timeout);
    } on TimeoutException {
      throw const ApiException(0, 'السيرفر تأخر بالرد. تأكد من النت وجرّب مرة تانية.');
    } catch (_) {
      throw const ApiException(0, 'ما قدرنا نوصل للسيرفر. تأكد من النت.');
    }
  }

  /// تجديد واحد بنفس اللحظة: طلبات متوازية أخدت 401 بتستنى نفس التجديد.
  Future<bool> _refresh(String used) => _refreshing ??= _doRefresh(used).whenComplete(() => _refreshing = null);

  Future<bool> _doRefresh(String used) async {
    // طلب تاني (أو تبويب تاني بنفس المتصفح) جدّد قبلنا.
    if (_session != null && _session!.accessToken != used) return true;
    final saved = await _store.read();
    if (saved != null && saved['accessToken'] != used) {
      _session = Session.fromJson(saved);
      return true;
    }
    final current = _session;
    if (current == null) return false;
    final http.Response r;
    try {
      r = await _send('POST', '/auth/refresh', const {}, {'refreshToken': current.refreshToken}, null);
    } on ApiException {
      return false; // انقطاع نت ما بيطلّع حدا
    }
    if (r.statusCode == 200) {
      final j = jsonDecode(utf8.decode(r.bodyBytes));
      await _setSession(current.withTokens(j['accessToken'], j['refreshToken']));
      return true;
    }
    if (const [400, 401, 403].contains(r.statusCode)) {
      // فحص التنبيهات بالخلفية (أو تبويب تاني) ممكن يكون جدّد بنفس اللحظة، فتوكننا صار قديم: بنستناه يحفظ قبل ما نطلّع المستخدم.
      await Future<void>.delayed(const Duration(milliseconds: 700));
      final other = await _store.read();
      if (other != null && other['refreshToken'] != current.refreshToken) {
        _session = Session.fromJson(other);
        return true;
      }
      await _setSession(null); // الجلسة انلغت: شاشة الدخول
    }
    return false;
  }

  static String? _errorCode(String body) {
    try {
      final j = jsonDecode(body);
      if (j is Map && j['title'] is String) return j['title'];
    } catch (_) {}
    return null;
  }

  static String _errorText(int status, String body) {
    try {
      final j = jsonDecode(body);
      if (j is Map && j['detail'] is String && (j['detail'] as String).trim().isNotEmpty) return j['detail'];
    } catch (_) {}
    return switch (status) {
      401 => 'انتهت جلستك - ادخل مرة تانية.',
      403 => 'ما عندك صلاحية لهالعملية.',
      429 => 'محاولات كتير - استنى شوي وجرّب.',
      _ => 'صار خطأ بالسيرفر ($status). جرّب مرة تانية.',
    };
  }
}
