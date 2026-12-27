import 'package:flutter/material.dart';

import 'api_client.dart';
import 'app_theme.dart';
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
  const SessionGate({super.key, required this.api, required this.title, required this.icon, required this.builder, this.waitingCount, this.onServerChange});
  @override
  State<SessionGate> createState() => _SessionGateState();
}

class _SessionGateState extends State<SessionGate> {
  late final _restored = widget.api.restore();
  bool _changing = false;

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
                  if (session != null) return widget.builder(context, session);
                  return LoginScreen(api: widget.api, title: widget.title, icon: widget.icon, onChangeServer: () => setState(() => _changing = true));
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

  @override
  void dispose() {
    _address.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    if (_busy) return;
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
      if (mounted) widget.onDone();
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
        if (!first) ...[const SizedBox(height: 8), TextButton(onPressed: _busy ? null : widget.onDone, child: const Text('رجوع'))],
      ],
    );
  }
}
