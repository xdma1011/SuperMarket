import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';

const _channel = MethodChannel('supermarket/sound');

/// صوت طلب زبون جديد. أندرويد: نغمة الإشعارات (MainActivity). الكمبيوتر: صوت التنبيه تبع النظام 3 مرات، لأنه قصير.
Future<void> ringNewOrder() async {
  try {
    if (!kIsWeb && defaultTargetPlatform == TargetPlatform.android) return await _channel.invokeMethod('ring');
    for (var i = 0; i < 3; i++) {
      await SystemSound.play(SystemSoundType.alert);
      if (i < 2) await Future<void>.delayed(const Duration(milliseconds: 450));
    }
  } catch (e) {
    debugPrint('ring: $e'); // الصوت مش أهم من الشاشة: الشريط الأحمر بيضل ظاهر
  }
}
