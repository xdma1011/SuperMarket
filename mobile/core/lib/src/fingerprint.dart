import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:local_auth/local_auth.dart';

import 'api_client.dart';
import 'device_store.dart';

/// قارئ بصمة الجهاز (بصمة أو وجه، وWindows Hello على ويندوز). المتصفح ولينوكس ما عندهم.
class FingerprintReader {
  const FingerprintReader();
  static final _auth = LocalAuthentication();
  static bool get _supported => !kIsWeb && defaultTargetPlatform != TargetPlatform.linux;

  /// في بصمة مسجّلة على الجهاز فعلًا، مش بس قارئ.
  Future<bool> available() async {
    if (!_supported) return false;
    try {
      return await _auth.isDeviceSupported() && (await _auth.getAvailableBiometrics()).isNotEmpty;
    } catch (e) {
      debugPrint('fingerprint: $e');
      return false;
    }
  }

  /// true = البصمة صح. false = المستخدم لغى. غير هيك [ApiException] برسالة جاهزة.
  Future<bool> ask(String reason) async {
    try {
      // رقم قفل الجهاز ممنوع كبديل: تلفون المحل رقمه بيعرفه الكل. ويندوز ما بيدعم هالخيار.
      return await _auth.authenticate(localizedReason: reason, biometricOnly: defaultTargetPlatform != TargetPlatform.windows);
    } on LocalAuthException catch (e) {
      debugPrint('fingerprint: $e');
      throw switch (e.code) {
        LocalAuthExceptionCode.userCanceled || LocalAuthExceptionCode.systemCanceled || LocalAuthExceptionCode.timeout || LocalAuthExceptionCode.userRequestedFallback => const _Cancelled(),
        LocalAuthExceptionCode.temporaryLockout || LocalAuthExceptionCode.biometricLockout => const ApiException(403, 'البصمة انقفلت من كثر المحاولات. ادخل بكلمة السر.'),
        _ => const ApiException(403, 'البصمة مش شغّالة على هالجهاز هلق. ادخل بكلمة السر.'),
      };
    }
  }
}

class _Cancelled implements Exception {
  const _Cancelled();
}

/// [FingerprintReader.ask] بس الإلغاء بيرجع false.
Future<bool> askFingerprint(FingerprintReader reader, String reason) async {
  try {
    return await reader.ask(reason);
  } on _Cancelled {
    return false;
  }
}

const _warning = 'أي بصمة مسجّلة على هالجهاز بتفتح حسابك، فلا تفعّلها على جهاز عليه بصمات غيرك.';

/// بعد الدخول بكلمة السر: عرض تفعيل البصمة، مرة وحدة لكل مستخدم على الجهاز.
Future<void> offerFingerprint(BuildContext context, ApiClient api) async {
  const askedKey = 'fingerprintAsked';
  final user = api.session?.userId;
  if (user == null || api.fingerprintName != null || !await api.fingerprint.available()) return;
  final disk = DeviceStore();
  final asked = [...?await disk.readJson(askedKey) as List?];
  if (asked.contains(user) || !context.mounted) return;
  await disk.writeJson(askedKey, [...asked, user]);
  if (!context.mounted) return;
  final yes = await showDialog<bool>(
    context: context,
    builder: (context) => AlertDialog(
      icon: const Icon(Icons.fingerprint, size: 40),
      title: const Text('تدخل ببصمتك المرة الجاية؟'),
      content: const Text('$_warning\n\nبتقدر توقفها من شاشة الخروج.'),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('لأ')),
        FilledButton(key: const Key('enableFingerprint'), onPressed: () => Navigator.pop(context, true), child: const Text('فعّلها')),
      ],
    ),
  );
  if (yes != true) return;
  try {
    await api.enableFingerprint();
  } catch (e) {
    debugPrint('fingerprint: $e');
    if (context.mounted) ScaffoldMessenger.of(context).showSnackBar(const SnackBar(content: Text('ما تفعّلت البصمة. بتقدر تجرّب من شاشة الخروج.')));
  }
}

/// مفتاح تشغيل البصمة للمستخدم الحالي (بشاشة الخروج). بيختفي على جهاز بلا بصمة.
class FingerprintSwitch extends StatefulWidget {
  final ApiClient api;
  const FingerprintSwitch({super.key, required this.api});
  @override
  State<FingerprintSwitch> createState() => _FingerprintSwitchState();
}

class _FingerprintSwitchState extends State<FingerprintSwitch> {
  bool _available = false;
  String? _error;

  @override
  void initState() {
    super.initState();
    widget.api.fingerprint.available().then((v) {
      if (mounted) setState(() => _available = v);
    });
  }

  Future<void> _set(bool on) async {
    String? error;
    try {
      on ? await widget.api.enableFingerprint() : await widget.api.disableFingerprint();
    } catch (e) {
      error = e is ApiException ? e.message : 'ما زبطت. جرّب مرة تانية.';
    }
    if (mounted) setState(() => _error = error);
  }

  @override
  Widget build(BuildContext context) => !_available && !widget.api.fingerprintOn
      ? const SizedBox.shrink()
      : SwitchListTile(
          key: const Key('fingerprintSwitch'),
          contentPadding: EdgeInsets.zero,
          secondary: const Icon(Icons.fingerprint),
          title: const Text('الدخول بالبصمة'),
          subtitle: Text(_error ?? (widget.api.fingerprintOn ? 'المرة الجاية بتدخل ببصمتك' : _warning), style: const TextStyle(fontSize: 13)),
          value: widget.api.fingerprintOn,
          onChanged: _set,
        );
}
