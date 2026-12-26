import 'dart:convert';
import 'dart:math';

import 'package:flutter/foundation.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:shared_preferences/shared_preferences.dart';

/// تخزين على الجهاز بلا كاش بالذاكرة: كل كتابة بتوصل للقرص قبل ما نكمّل، وتبويبين بنفس المتصفح بيشوفوا نفس البيانات.
class DeviceStore {
  final _prefs = SharedPreferencesAsync();

  Future<String?> read(String key) => _prefs.getString(key);
  Future<void> write(String key, String value) => _prefs.setString(key, value);
  Future<void> remove(String key) => _prefs.remove(key);
  Future<List<String>> keys(String prefix) async => (await _prefs.getKeys()).where((k) => k.startsWith(prefix)).toList();

  Future<dynamic> readJson(String key) async {
    final text = await read(key);
    return text == null ? null : jsonDecode(text);
  }

  Future<void> writeJson(String key, Object value) => write(key, jsonEncode(value));
}

/// توكن الدخول: Keystore على أندرويد. المتصفح ما عنده مكان مشفّر فعلًا، فتخزينه العادي (نفس لوحة الإدارة).
class SessionStore {
  static const _key = 'session';
  final _secure = const FlutterSecureStorage();
  late final _plain = DeviceStore();

  Future<Map<String, dynamic>?> read() async {
    final text = kIsWeb ? await _plain.read(_key) : await _secure.read(key: _key);
    return text == null ? null : jsonDecode(text) as Map<String, dynamic>;
  }

  Future<void> write(Map<String, dynamic> session) =>
      kIsWeb ? _plain.write(_key, jsonEncode(session)) : _secure.write(key: _key, value: jsonEncode(session));

  Future<void> clear() => kIsWeb ? _plain.remove(_key) : _secure.delete(key: _key);
}

final _random = Random.secure();

/// GUID عشوائي (v4) - مفتاح عدم التكرار لكل عملية مصاري.
String newRequestId() {
  final b = List<int>.generate(16, (_) => _random.nextInt(256));
  b[6] = (b[6] & 0x0f) | 0x40;
  b[8] = (b[8] & 0x3f) | 0x80;
  final h = b.map((x) => x.toRadixString(16).padLeft(2, '0')).join();
  return '${h.substring(0, 8)}-${h.substring(8, 12)}-${h.substring(12, 16)}-${h.substring(16, 20)}-${h.substring(20)}';
}
