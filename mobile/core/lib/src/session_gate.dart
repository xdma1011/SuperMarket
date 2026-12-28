import 'package:flutter/material.dart';

import 'api_client.dart';
import 'app_theme.dart';
import 'design.dart';
import 'fingerprint.dart';
import 'server_address.dart';
import 'widgets.dart';

/// بداية التطبيق: بلا سيرفر = شاشة العنوان، بلا جلسة = شاشة الدخول، وبعدها التطبيق.
class SessionGate extends StatefulWidget {
  final ApiClient api;
  final String title;
  final IconData icon;
  final Widget Function(BuildContext context, Session session) builder;

  /// كم عملية محفوظة على الجهاز لسا ما وصلت للسيرفر الحالي (بيعات الكاشير).
  final Future<int> Function()? waitingCount;

  /// مسح اللي بيخص السيرفر القديم (أصناف وأسعار) قبل الانتقال.
  final Future<void> Function()? onServerChange;

  /// صاحب البصمة لازم يحطها كل ما يفتح التطبيق، أو يرجعله بعد هالمدة. null = بس بعد «خروج» (الكاشير: البيع ما بيوقف على بصمة).
  final Duration? relockAfter;
  const SessionGate({super.key, this.relockAfter, required this.api, required this.title, required this.icon, required this.builder, this.waitingCount, this.onServerChange});
  @override
  State<SessionGate> createState() => _SessionGateState();
}

class _SessionGateState extends State<SessionGate> with WidgetsBindingObserver {
  late final _restored = widget.api.restore().then((_) {
    if (widget.relockAfter != null) widget.api.lock();
  });
  bool _changing = false;
  DateTime? _left;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    super.dispose();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    final after = widget.relockAfter;
    if (after == null) return;
    if (state == AppLifecycleState.paused) _left = DateTime.now();
    if (state != AppLifecycleState.resumed || _left == null) return;
    final away = DateTime.now().difference(_left!);
    _left = null;
    if (!widget.api.fingerprintOn || (away < after && !away.isNegative)) return;
    // أي صفحة مفتوحة فوق الرئيسية كانت بتضل ظاهرة فوق شاشة القفل.
    Navigator.of(context).popUntil((route) => route.isFirst);
    widget.api.lock();
  }

  @override
  Widget build(BuildContext context) => FutureBuilder(
        future: _restored,
        builder: (context, snapshot) => snapshot.connectionState != ConnectionState.done
            ? const Scaffold(body: Center(child: CircularProgressIndicator()))
            : ListenableBuilder(
                listenable: widget.api,
                builder: (context, _) {
                  final server = widget.api.baseUrl, session = widget.api.session;
                  if (server == null || _changing) {
                    return ServerScreen(
                      api: widget.api,
                      icon: widget.icon,
                      waitingCount: widget.waitingCount,
                      onServerChange: widget.onServerChange,
                      onDone: () => setState(() => _changing = false),
                    );
                  }
                  if (session != null && !widget.api.locked) return widget.builder(context, session);
                  return LoginScreen(api: widget.api, title: widget.title, icon: widget.icon, onChangeServer: () => setState(() => _changing = true), onPassword: () => offerFingerprint(this.context, widget.api));
                },
              ),
      );
}

/// عنوان السيرفر: بيتجرّب فعليًا قبل ما ينحفظ، فعنوان غلط ما بيوصل لشاشة الدخول.
class ServerScreen extends StatefulWidget {
  final ApiClient api;
  final IconData icon;
  final Future<int> Function()? waitingCount;
  final Future<void> Function()? onServerChange;
  final VoidCallback onDone;
  const ServerScreen({super.key, required this.api, required this.icon, required this.onDone, this.waitingCount, this.onServerChange});
  @override
  State<ServerScreen> createState() => _ServerScreenState();
}

class _ServerScreenState extends State<ServerScreen> {
  late final _address = TextEditingController(text: widget.api.baseUrl == null ? '' : displayServer(widget.api.baseUrl!));
  bool _busy = false;
  String? _error;
  List<String> _saved = [];

  /// null = لسا بيتجرّب، true = بيرد، false = ما بيرد.
  final _alive = <String, bool?>{};

  @override
  void initState() {
    super.initState();
    _loadSaved();
  }

  Future<void> _loadSaved() async {
    final saved = await widget.api.servers();
    if (!mounted) return;
    setState(() => _saved = saved);
    for (final url in saved) {
      widget.api.checkServer(url, timeout: const Duration(seconds: 5)).then((_) => true, onError: (Object _) => false).then((ok) {
        if (mounted) setState(() => _alive[url] = ok);
      });
    }
  }

  @override
  void dispose() {
    _address.dispose();
    super.dispose();
  }

  Future<void> _submit([String? saved]) async {
    if (_busy) return;
    if (saved != null) _address.text = displayServer(saved);
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final url = parseServerAddress(_address.text);
      await widget.api.checkServer(url);
      if (url != widget.api.baseUrl) {
        final waiting = await widget.waitingCount?.call() ?? 0;
        if (waiting > 0 && !await _sameShop(waiting)) return;
        await widget.onServerChange?.call();
        await widget.api.useServer(url);
      }
      if (!mounted) return;
      ScaffoldMessenger.of(context).showSnackBar(SnackBar(
          backgroundColor: AppColors.green,
          content: Row(children: [
            const Icon(Icons.check_circle, color: Colors.white),
            const SizedBox(width: 10),
            Expanded(child: Text('شبك على السيرفر \u2066${displayServer(url)}\u2069')),
          ])));
      widget.onDone();
    } on FormatException catch (e) {
      if (mounted) setState(() => _error = e.message);
    } catch (e) {
      if (mounted) setState(() => _error = errorText(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  /// IP كمبيوتر المحل بيتغيّر لحاله، فالمنع الكامل بيحبس البيعات. اللي بيعرف إذا هو نفس السيرفر هو الموظف.
  Future<bool> _sameShop(int waiting) async {
    if (!mounted) return false;
    final ok = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('هاد نفس سيرفر المحل؟'),
        content: Text('على هالجهاز $waiting بيعة لسا ما وصلت للسيرفر.\n\nإذا نفس السيرفر وتغيّر عنوانه بس، كمّل وبتنبعت عليه.\nإذا سيرفر محل تاني، إلغِ وابعتهم للسيرفر القديم أول.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('إلغاء')),
          FilledButton(key: const Key('sameServer'), onPressed: () => Navigator.pop(context, true), child: const Text('نفس السيرفر')),
        ],
      ),
    );
    return ok ?? false;
  }

  Widget _savedTile(int number, String url) {
    final alive = _alive[url];
    return Card(
      clipBehavior: Clip.antiAlias,
      child: ListTile(
        key: Key('saved-$number'),
        enabled: !_busy,
        contentPadding: const EdgeInsetsDirectional.only(start: 12, end: 4),
        leading: CircleAvatar(
            radius: 16,
            backgroundColor: number == 1 ? AppColors.accent : AppColors.accentSoft,
            child: Text('$number', textScaler: TextScaler.noScaling, style: TextStyle(fontSize: 14, fontWeight: FontWeight.w700, color: number == 1 ? Colors.white : AppColors.accent))),
        title: Text(displayServer(url), textDirection: TextDirection.ltr, textAlign: TextAlign.right, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
        subtitle: Text(
            '${alive == null ? 'جارٍ التجربة…' : (alive ? 'شغّال' : 'ما بيرد')}${url == widget.api.baseUrl ? ' · الحالي' : (number == 1 ? ' · الأحدث' : '')}',
            style: TextStyle(fontSize: 13, color: alive == null ? AppColors.ink2 : (alive ? AppColors.green : AppColors.red))),
        trailing: IconButton(
            tooltip: 'شيله من القائمة',
            icon: const Icon(Icons.close, size: 18),
            onPressed: () async {
              await widget.api.forgetServer(url);
              if (mounted) setState(() => _saved = _saved.where((s) => s != url).toList());
            }),
        onTap: () => _submit(url),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final first = widget.api.baseUrl == null;
    return EntryScaffold(
      icon: widget.icon,
      title: 'عنوان السيرفر',
      subtitle: first ? 'مرة وحدة بس، وبنحفظه على هالجهاز' : 'بيتغيّر بس إذا العنوان الجديد ردّ',
      children: [
        TextField(
          key: const Key('server'),
          controller: _address,
          textDirection: TextDirection.ltr,
          keyboardType: TextInputType.url,
          autocorrect: false,
          enableSuggestions: false,
          onSubmitted: (_) => _submit(),
          decoration: const InputDecoration(labelText: 'العنوان', hintText: '192.168.1.20', hintTextDirection: TextDirection.ltr, prefixIcon: Icon(Icons.dns_outlined)),
        ),
        const SizedBox(height: 10),
        const Text('على شبكة المحل: رقم كمبيوتر السيرفر، زي 192.168.1.20\nعلى الإنترنت: الرابط كامل، زي https://shop.example.com', style: TextStyle(fontSize: 13, height: 1.7, color: AppColors.ink2)),
        if (_error != null) ...[const SizedBox(height: 12), MessageBanner(_error!)],
        const SizedBox(height: 20),
        FilledButton(key: const Key('connect'), onPressed: _busy ? null : _submit, child: Text(_busy ? 'جارٍ التجربة…' : 'اتصل')),
        if (_saved.isNotEmpty) ...[
          const SizedBox(height: 20),
          const SectionTitle('سيرفرات استعملتها'),
          const SizedBox(height: 8),
          for (final (i, url) in _saved.indexed) Padding(padding: const EdgeInsets.only(bottom: 8), child: _savedTile(i + 1, url)),
        ],
        if (!first) ...[const SizedBox(height: 8), TextButton(onPressed: _busy ? null : widget.onDone, child: const Text('رجوع'))],
      ],
    );
  }
}
