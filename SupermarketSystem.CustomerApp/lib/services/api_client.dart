import 'dart:async';
import 'dart:convert';
import 'package:http/http.dart' as http;
import '../config/api_config.dart';
import 'secure_storage_service.dart';

/// استثناء موحَّد لأي فشل HTTP - يحمل رسالة عربية جاهزة للعرض مباشرة
/// (الباك إند يرجّع {detail} أو {message} عربي جاهز بأغلب الأخطاء).
class ApiException implements Exception {
  final int statusCode;
  final String message;
  ApiException(this.statusCode, this.message);

  @override
  String toString() => message;
}

/// غلاف HTTP موحَّد - كل نداء API بالتطبيق لازم يمر من هون، نفس مبدأ
/// ApiClient بلوحة الإدارة (Angular). يرفق توكن هوية الزبون تلقائيًا لو
/// موجود - السيرفر بيعرف الزبون من التوكن بس (23/12/2026)، مش من رقم مبعوث بالطلب.
class ApiClient {
  static final ApiClient instance = ApiClient._internal();
  ApiClient._internal();

  static const _timeout = Duration(seconds: 20);

  /// بينادى لما السيرفر يرفض توكن الزبون (401) - main.dart بيرجّعه لشاشة الدخول.
  Future<void> Function()? onSessionExpired;

  Uri _uri(String path, [Map<String, dynamic>? query]) {
    final cleanQuery = <String, String>{};
    query?.forEach((key, value) {
      if (value != null) {
        cleanQuery[key] = value.toString();
      }
    });
    return Uri.parse('${ApiConfig.baseUrl}$path').replace(queryParameters: cleanQuery.isEmpty ? null : cleanQuery);
  }

  Future<dynamic> get(String path, {Map<String, dynamic>? query}) => _send((headers) => http.get(_uri(path, query), headers: headers));

  Future<dynamic> post(String path, {Object? body}) =>
      _send((headers) => http.post(_uri(path), headers: headers, body: body == null ? null : jsonEncode(body)));

  Future<dynamic> put(String path, {Object? body}) =>
      _send((headers) => http.put(_uri(path), headers: headers, body: body == null ? null : jsonEncode(body)));

  Future<dynamic> _send(Future<http.Response> Function(Map<String, String> headers) request) async {
    final token = await SecureStorageService.instance.readAccessToken();
    final http.Response response;
    try {
      response = await request({
        'Content-Type': 'application/json',
        if (token != null) 'Authorization': 'Bearer $token',
      }).timeout(_timeout);
    } on TimeoutException {
      throw ApiException(0, 'السيرفر تأخر بالرد. تأكد من النت وجرّب مرة تانية.');
    } catch (_) {
      // http بيرمي نوع مختلف لكل منصة (SocketException، ClientException...) - كلها نفس المعنى للزبون.
      throw ApiException(0, 'ما قدرنا نوصل للمحل. تأكد من اتصالك بالإنترنت.');
    }
    if (response.statusCode == 401 && token != null) {
      await onSessionExpired?.call();
    }
    return _handle(response);
  }

  dynamic _handle(http.Response response) {
    if (response.statusCode >= 200 && response.statusCode < 300) {
      if (response.body.isEmpty) {
        return null;
      }
      return jsonDecode(utf8.decode(response.bodyBytes));
    }

    String message = 'صار خطأ غير متوقَّع (${response.statusCode}). جرّب مرة تانية.';
    try {
      final decoded = jsonDecode(utf8.decode(response.bodyBytes));
      if (decoded is Map<String, dynamic>) {
        message = (decoded['detail'] ?? decoded['message'] ?? message).toString();
      }
    } catch (_) {
      // جسم الرد مش JSON صالح - نكتفي بالرسالة الافتراضية أعلاه.
    }

    throw ApiException(response.statusCode, message);
  }
}
