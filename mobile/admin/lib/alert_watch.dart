import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_local_notifications/flutter_local_notifications.dart';
import 'package:spkt_core/spkt_core.dart';
import 'package:workmanager/workmanager.dart';

/// تنبيه خطير بيوصل والتطبيق مسكّر (أندرويد). بلا Firebase: التلفون نفسه بيسأل السيرفر كل ربع ساعة تقريبًا (أقل مدة بيسمح فيها أندرويد)،
/// فلازم يكون واصل للسيرفر (شبكة المحل أو VPN). برّا المحل: تلغرام هو اللي بيوصل فورًا.
class AlertWatch {
  static const _task = 'critical-alerts', _seenKey = 'alertedIds', _keep = 200;
  static final _plugin = FlutterLocalNotificationsPlugin();

  /// كبسة على التنبيه بتفتح تبويب التنبيهات.
  static final opened = ValueNotifier<int>(0);
  static bool get _supported => !kIsWeb && defaultTargetPlatform == TargetPlatform.android;

  /// بعد الدخول. فشلها (تلفون رافض الإذن مثلًا) ما بيوقف التطبيق.
  static Future<void> start() async {
    if (!_supported) return;
    try {
      await _initialize();
      await _plugin.resolvePlatformSpecificImplementation<AndroidFlutterLocalNotificationsPlugin>()?.requestNotificationsPermission();
      if ((await _plugin.getNotificationAppLaunchDetails())?.didNotificationLaunchApp ?? false) opened.value++;
      await Workmanager().initialize(alertWatchMain);
      await Workmanager().registerPeriodicTask(_task, _task,
          frequency: const Duration(minutes: 15), existingWorkPolicy: ExistingPeriodicWorkPolicy.keep, constraints: Constraints(networkType: NetworkType.connected));
    } catch (e) {
      debugPrint('alert watch: $e');
    }
  }

  static Future<void> stop() async {
    if (!_supported) return;
    try {
      await Workmanager().cancelByUniqueName(_task);
      await _plugin.cancelAll();
    } catch (e) {
      debugPrint('alert watch: $e');
    }
  }

  static Future<void> _initialize() => _plugin.initialize(
      settings: const InitializationSettings(android: AndroidInitializationSettings('@mipmap/ic_launcher')), onDidReceiveNotificationResponse: (_) => opened.value++);

  static Future<void> show(String title, String body) => _plugin.show(
        id: 1,
        title: title,
        body: body,
        notificationDetails: NotificationDetails(
          android: AndroidNotificationDetails('critical', 'تنبيهات خطيرة',
              channelDescription: 'عجز صندوق، نقص جرد، قفل حساب...',
              importance: Importance.max,
              priority: Priority.high,
              // المبالغ ما بتبين والشاشة مقفولة.
              visibility: NotificationVisibility.private,
              styleInformation: BigTextStyleInformation(body)),
        ),
      );

  /// الخطير غير المقروء اللي لسا ما نبّهنا عليه. كذا واحد = تنبيه واحد. بترمي لو السيرفر مش واصل، وبلا ما تعلّم إشي.
  static Future<void> check(ApiClient api, DeviceStore disk, Future<void> Function(String title, String body) show) async {
    await api.restore();
    if (api.session == null || api.baseUrl == null) return;
    final items = (await api.get('/notifications', {'severity': 'Critical', 'unreadOnly': true, 'pageNumber': 1, 'pageSize': 50}))['items'] as List;
    final seen = [...?await disk.readJson(_seenKey) as List?];
    final fresh = [for (final n in items) if (!seen.contains(n['id'])) n];
    if (fresh.isEmpty) return;
    await (fresh.length == 1
        ? show('🔴 ${fresh.single['title']}', fresh.single['message'])
        : show('🔴 ${fresh.length} تنبيهات خطيرة', [for (final n in fresh.take(6)) '• ${n['title']}', if (fresh.length > 6) 'و${fresh.length - 6} غيرهم'].join('\n')));
    await disk.writeJson(_seenKey, [for (final n in fresh) n['id'], ...seen].take(_keep).toList());
  }

  /// اللي انعرض قدامه والتطبيق مفتوح ما بينبّه عليه بعدين.
  static Future<void> markSeen(Iterable<String> ids) async {
    final disk = DeviceStore();
    final seen = [...?await disk.readJson(_seenKey) as List?];
    final fresh = ids.where((id) => !seen.contains(id)).toList();
    if (fresh.isNotEmpty) await disk.writeJson(_seenKey, [...fresh, ...seen].take(_keep).toList());
  }
}

/// بيشتغل لحاله بلا شاشة، بعملية منفصلة عن التطبيق.
@pragma('vm:entry-point')
void alertWatchMain() {
  Workmanager().executeTask((_, __) async {
    WidgetsFlutterBinding.ensureInitialized();
    try {
      await AlertWatch._initialize();
      await AlertWatch.check(ApiClient(appType: 'Admin', clientName: 'AdminMobile'), DeviceStore(), AlertWatch.show);
    } catch (e) {
      debugPrint('alert watch: $e'); // السيرفر مش واصل: الدورة الجاية
    }
    return true;
  });
}
