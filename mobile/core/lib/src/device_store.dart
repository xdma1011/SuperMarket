import 'dart:convert';
import 'dart:math';

import 'package:flutter/foundation.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:shared_preferences/shared_preferences.dart';

import 'disk_files.dart' if (dart.library.io) 'disk_files_io.dart';

/// تخزين على الجهاز بلا كاش بالذاكرة: كل كتابة بتوصل للقرص قبل ما نكمّل، وتبويبين بنفس المتصفح بيشوفوا نفس البيانات.
class DeviceStore {
  static final _files = DiskFiles.open();
  late final _prefs = SharedPreferencesAsync();

  Future<String?> read(String key) => _files?.read(key) ?? _prefs.getString(key);
  Future<void> write(String key, String value) => _files?.write(key, value) ?? _prefs.setString(key, value);
  Future<void> remove(String key) => _files?.remove(key) ?? _prefs.remove(key);
  Future<List<String>> keys(String prefix) async => [...await (_files?.keys() ?? _prefs.getKeys())].where((k) => k.startsWith(prefix)).toList();

  Future<dynamic> readJson(String key) async {
    final text = await read(key);
    return text == null ? null : jsonDecode(text);
  }

  Future<void> writeJson(String key, Object value) => write(key, jsonEncode(value));
}

/// توكن الدخول: Keystore على أندرويد، وتشفير ويندوز لحساب المستخدم. المتصفح ما عنده مكان مشفّر فعلًا، فتخزينه العادي (نفس لوحة
/// الإدارة). لينوكس للفحص بس، وبلا keyring بيوقع، فملف عادي.
class SessionStore {
  final String _key;
  SessionStore([this._key = 'session']);
  static final _usePlain = kIsWeb || defaultTargetPlatform == TargetPlatform.linux;
  final _secure = const FlutterSecureStorage();
  late final _plain = DeviceStore();

  Future<Map<String, dynamic>?> read() async {
    final text = _usePlain ? await _plain.read(_key) : await _secure.read(key: _key);
    return text == null ? null : jsonDecode(text) as Map<String, dynamic>;
  }

  Future<void> write(Map<String, dynamic> session) =>
      _usePlain ? _plain.write(_key, jsonEncode(session)) : _secure.write(key: _key, value: jsonEncode(session));

  Future<void> clear() => _usePlain ? _plain.remove(_key) : _secure.delete(key: _key);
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
