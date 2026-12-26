import 'dart:async';
import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:http/http.dart' as http;

import 'device_store.dart';

/// فشل طلب برسالة عربية جاهزة. status = 0: ما وصلنا للسيرفر (نت).
class ApiException implements Exception {
  final int status;
  final String message;
  const ApiException(this.status, this.message);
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
  /// `--dart-define=API_BASE_URL=https://عنوان-السيرفر/api/v1`. الافتراضي = السيرفر على نفس الجهاز.
  static const baseUrl = String.fromEnvironment('API_BASE_URL', defaultValue: 'http://localhost:5000/api/v1');
  static const _timeout = Duration(seconds: 20);

  /// "Cashier" أو "Admin" - نوع الجلسة بالسيرفر.
  final String appType;

  /// اسم التطبيق بترويسة X-Client-App. مش "Cashier": الحد الأدنى للنسخة بالإعدادات بيخص كاشير ويندوز.
  final String clientName;
  final http.Client _http;
  final _store = SessionStore();
  Session? _session;
  Future<bool>? _refreshing;

  ApiClient({required this.appType, required this.clientName, http.Client? httpClient}) : _http = httpClient ?? http.Client();

  Session? get session => _session;

  Future<void> restore() async {
    try {
      final saved = await _store.read();
      _session = saved == null ? null : Session.fromJson(saved);
    } catch (_) {
      _session = null; // جلسة تالفة = دخول من جديد
    }
    notifyListeners();
  }

  Future<void> login(String username, String password) async {
    final j = await _request('POST', '/auth/login',
        body: {'username': username, 'password': password, 'appType': appType, 'deviceInfo': clientName}, authenticated: false);
    await _setSession(Session.fromJson(j));
  }

  Future<void> logout() async {
    final refresh = _session?.refreshToken;
    if (refresh != null) {
      try {
        await _request('POST', '/auth/logout', body: {'refreshToken': refresh});
      } on ApiException {
        // بلا نت: الجلسة بتنتهي لحالها بالسيرفر.
      }
    }
    await _setSession(null);
  }

  Future<void> _setSession(Session? value) async {
    _session = value;
    value == null ? await _store.clear() : await _store.write(value.toJson());
    notifyListeners();
  }

  Future<dynamic> get(String path, [Map<String, Object?> query = const {}]) => _request('GET', path, query: query);
  Future<dynamic> post(String path, Object? body) => _request('POST', path, body: body);

  Future<dynamic> _request(String method, String path,
      {Map<String, Object?> query = const {}, Object? body, bool authenticated = true}) async {
    final used = authenticated ? _session?.accessToken : null;
    var response = await _send(method, path, query, body, used);
    if (response.statusCode == 401 && used != null && await _refresh(used)) {
      response = await _send(method, path, query, body, _session?.accessToken);
    }
    final text = utf8.decode(response.bodyBytes, allowMalformed: true);
    if (response.statusCode >= 200 && response.statusCode < 300) return text.isEmpty ? null : jsonDecode(text);
    throw ApiException(response.statusCode, _errorText(response.statusCode, text));
  }

  Future<http.Response> _send(String method, String path, Map<String, Object?> query, Object? body, String? token) async {
    final q = {for (final e in query.entries) if (e.value != null) e.key: '${e.value}'};
    final request = http.Request(method, Uri.parse('$baseUrl$path').replace(queryParameters: q.isEmpty ? null : q))
      ..headers.addAll({
        'X-Client-App': clientName,
        'X-Client-Version': '1.0.0',
        if (token != null) 'Authorization': 'Bearer $token',
        if (body != null) 'Content-Type': 'application/json; charset=utf-8',
      });
    if (body != null) request.bodyBytes = utf8.encode(body is String ? body : jsonEncode(body));
    try {
      return await _http.send(request).then(http.Response.fromStream).timeout(_timeout);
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
    if (const [400, 401, 403].contains(r.statusCode)) await _setSession(null); // الجلسة انلغت: شاشة الدخول
    return false;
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
