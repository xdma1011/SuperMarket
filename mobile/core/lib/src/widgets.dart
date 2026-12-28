import 'package:flutter/material.dart';

import 'api_client.dart';
import 'app_theme.dart';
import 'arabic_labels.dart';
import 'design.dart';
import 'server_address.dart';

/// MaterialApp عربي يمين-يسار بنفس الشكل بكل التطبيقات.
class SpktApp extends StatelessWidget {
  final String title;
  final Widget home;
  const SpktApp({super.key, required this.title, required this.home});

  @override
  Widget build(BuildContext context) => MaterialApp(
        title: title,
        debugShowCheckedModeBanner: false,
        theme: buildAppTheme(),
        localizationsDelegates: const [ArabicLabels.delegate],
        builder: (context, child) => Directionality(textDirection: TextDirection.rtl, child: child!),
        home: home,
      );
}

String errorText(Object error) => error is ApiException ? error.message : 'صار خطأ غير متوقّع. جرّب مرة تانية.';

class Panel extends StatelessWidget {
  final Widget child;
  final EdgeInsetsGeometry padding;
  const Panel({super.key, required this.child, this.padding = const EdgeInsets.all(16)});
  @override
  Widget build(BuildContext context) => Card(child: Padding(padding: padding, child: child));
}

class AmountRow extends StatelessWidget {
  final String label, value;
  final bool strong;
  final Color? color;
  const AmountRow(this.label, this.value, {super.key, this.strong = false, this.color});

  @override
  Widget build(BuildContext context) {
    final style = TextStyle(
        fontSize: strong ? 18 : 14.5, fontWeight: strong ? FontWeight.w700 : FontWeight.w400, color: color ?? (strong ? AppColors.ink : AppColors.ink2));
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 4),
      child: Row(mainAxisAlignment: MainAxisAlignment.spaceBetween, children: [
        Expanded(child: Text(label, style: style)),
        const SizedBox(width: 12),
        // المبلغ دايمًا يسار-يمين، عشان السالب تطلع إشارته بمكانها.
        Text(value, textDirection: TextDirection.ltr, style: style),
      ]),
    );
  }
}

enum BannerKind { error, warning, success }

class MessageBanner extends StatelessWidget {
  final String message;
  final BannerKind kind;
  const MessageBanner(this.message, {super.key, this.kind = BannerKind.error});

  @override
  Widget build(BuildContext context) {
    final (color, soft, icon) = switch (kind) {
      BannerKind.error => (AppColors.red, AppColors.redSoft, Icons.error_outline),
      BannerKind.warning => (AppColors.amber, AppColors.amberSoft, Icons.info_outline),
      BannerKind.success => (AppColors.green, AppColors.greenSoft, Icons.check_circle_outline),
    };
    return Semantics(
      liveRegion: true,
      child: Container(
        width: double.infinity,
        padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(color: soft, borderRadius: BorderRadius.circular(12)),
        child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Icon(icon, color: color, size: 20),
          const SizedBox(width: 8),
          Expanded(child: Text(message, style: TextStyle(color: color, height: 1.5))),
        ]),
      ),
    );
  }
}

class EmptyState extends StatelessWidget {
  final IconData icon;
  final String title;
  final String? message;
  const EmptyState({super.key, required this.icon, required this.title, this.message});
  @override
  Widget build(BuildContext context) => Center(
        child: SingleChildScrollView(
          padding: const EdgeInsets.all(24),
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            Container(
                width: 84, height: 84, decoration: const BoxDecoration(color: AppColors.accentSoft, shape: BoxShape.circle), child: Icon(icon, size: 40, color: AppColors.accent)),
            const SizedBox(height: 14),
            Text(title, textAlign: TextAlign.center, style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w700)),
            if (message != null) ...[const SizedBox(height: 6), Text(message!, textAlign: TextAlign.center, style: const TextStyle(color: AppColors.ink2, height: 1.6))],
          ]),
        ),
      );
}

/// بيحمّل بيانات وبيعرضها: انتظار، خطأ مع إعادة، وسحب للتحديث. رد قديم ما بيكتب فوق طلب أحدث.
class Loader<T> extends StatefulWidget {
  final Future<T> Function() load;
  final Widget Function(BuildContext context, T data, Future<void> Function() reload) builder;

  /// إطار حول المحتوى بكل حالاته (انتظار، خطأ، بيانات) - لشاشة عنوانها من نفس البيانات. data = null قبل ما توصل.
  final Widget Function(BuildContext context, Widget content, T? data)? frame;
  const Loader({super.key, required this.load, required this.builder, this.frame});
  @override
  State<Loader<T>> createState() => _LoaderState<T>();
}

class _LoaderState<T> extends State<Loader<T>> {
  T? _data;
  Object? _error;
  int _ticket = 0;

  @override
  void initState() {
    super.initState();
    _run();
  }

  Future<void> _run() async {
    final ticket = ++_ticket;
    try {
      final data = await widget.load();
      if (!mounted || ticket != _ticket) return;
      setState(() {
          _data = data;
          _error = null;
        });
    } catch (e) {
      // خطأ = ما بنعرض أرقام قديمة كأنها جديدة.
      if (!mounted || ticket != _ticket) return;
      setState(() {
          _data = null;
          _error = e;
        });
    }
  }

  @override
  Widget build(BuildContext context) {
    final content = _content(context);
    return widget.frame?.call(context, content, _data) ?? content;
  }

  Widget _content(BuildContext context) {
    if (_error != null) {
      return Center(
        child: Padding(
          padding: const EdgeInsets.all(24),
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            MessageBanner(errorText(_error!)),
            const SizedBox(height: 16),
            OutlinedButton(
                onPressed: () {
                  setState(() => _error = null);
                  _run();
                },
                child: const Text('جرّب مرة تانية')),
          ]),
        ),
      );
    }
    final data = _data;
    if (data == null) return const Center(child: CircularProgressIndicator());
    return RefreshIndicator(onRefresh: _run, child: widget.builder(context, data, _run));
  }
}

/// شاشة الدخول المشتركة.
class LoginScreen extends StatefulWidget {
  final ApiClient api;
  final String title;
  final IconData icon;
  final VoidCallback? onChangeServer;

  /// بعد دخول ناجح بكلمة السر.
  final VoidCallback? onPassword;
  const LoginScreen({super.key, required this.api, required this.title, required this.icon, this.onChangeServer, this.onPassword});
  @override
  State<LoginScreen> createState() => _LoginScreenState();
}

class _LoginScreenState extends State<LoginScreen> {
  final _user = TextEditingController(), _password = TextEditingController();
  bool _busy = false;
  String? _error;

  @override
  void initState() {
    super.initState();
    if (widget.api.locked) WidgetsBinding.instance.addPostFrameCallback((_) => _fingerprint());
  }

  Future<void> _fingerprint() => _run(() async => widget.api.enterWithFingerprint());

  @override
  void dispose() {
    _user.dispose();
    _password.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    if (_busy) return;
    if (_user.text.trim().isEmpty || _password.text.isEmpty) return setState(() => _error = 'اكتب اسم المستخدم وكلمة السر.');
    final entered = widget.onPassword;
    await _run(() async {
      await widget.api.login(_user.text.trim(), _password.text);
      entered?.call();
    });
  }

  Future<void> _run(Future<void> Function() enter) async {
    if (_busy || !mounted) return;
    setState(() {
          _busy = true;
          _error = null;
        });
    try {
      await enter();
    } catch (e) {
      if (mounted) setState(() => _error = errorText(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) => EntryScaffold(
        icon: widget.icon,
        title: widget.title,
        subtitle: 'ادخل بحسابك عشان تبلّش',
        children: [
          if (widget.api.canEnterWithFingerprint) ...[
            FilledButton.icon(
                key: const Key('fingerprintLogin'),
                onPressed: _busy ? null : _fingerprint,
                icon: const Icon(Icons.fingerprint, size: 26),
                label: Text('ادخل بالبصمة — ${widget.api.fingerprintName}', maxLines: 1, overflow: TextOverflow.ellipsis)),
            const SizedBox(height: 16),
            const Center(child: Text('أو بكلمة السر', style: TextStyle(fontSize: 13, color: AppColors.ink2))),
            const SizedBox(height: 12),
          ],
          TextField(
              key: const Key('username'),
              controller: _user,
              autofillHints: const [AutofillHints.username],
              textInputAction: TextInputAction.next,
              decoration: const InputDecoration(labelText: 'اسم المستخدم', prefixIcon: Icon(Icons.person_outline))),
          const SizedBox(height: 12),
          TextField(
              key: const Key('password'),
              controller: _password,
              obscureText: true,
              autofillHints: const [AutofillHints.password],
              onSubmitted: (_) => _submit(),
              decoration: const InputDecoration(labelText: 'كلمة السر', prefixIcon: Icon(Icons.lock_outline))),
          if (_error != null) ...[const SizedBox(height: 12), MessageBanner(_error!)],
          const SizedBox(height: 20),
          FilledButton(key: const Key('login'), onPressed: _busy ? null : _submit, child: Text(_busy ? 'جارٍ الدخول…' : 'دخول')),
          if (widget.onChangeServer != null) ...[
            const SizedBox(height: 16),
            TextButton.icon(
              key: const Key('changeServer'),
              onPressed: _busy ? null : widget.onChangeServer,
              icon: const Icon(Icons.dns_outlined, size: 18),
              label: Text('السيرفر: \u2066${displayServer(widget.api.baseUrl ?? '')}\u2069', maxLines: 2, overflow: TextOverflow.ellipsis),
            ),
          ],
        ],
      );
}

/// إطار شاشات البداية (الدخول وعنوان السيرفر).
class EntryScaffold extends StatelessWidget {
  final IconData icon;
  final String title, subtitle;
  final List<Widget> children;
  const EntryScaffold({super.key, required this.icon, required this.title, required this.subtitle, required this.children});

  @override
  Widget build(BuildContext context) => Scaffold(
        body: SafeArea(
          child: Center(
            child: SingleChildScrollView(
              padding: const EdgeInsets.all(24),
              child: ConstrainedBox(
                constraints: const BoxConstraints(maxWidth: 420),
                child: AutofillGroup(
                  child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                    Center(
                      child: Container(
                        width: 92,
                        height: 92,
                        decoration: BoxDecoration(
                          gradient: const LinearGradient(begin: Alignment.topRight, end: Alignment.bottomLeft, colors: HeroCard.brand),
                          borderRadius: BorderRadius.circular(28),
                          boxShadow: [BoxShadow(color: HeroCard.brand.last.withAlpha(70), blurRadius: 22, offset: const Offset(0, 10))],
                        ),
                        child: Icon(icon, size: 46, color: Colors.white),
                      ),
                    ),
                    const SizedBox(height: 20),
                    Text(title, textAlign: TextAlign.center, style: const TextStyle(fontSize: 26, fontWeight: FontWeight.w700)),
                    Text(subtitle, textAlign: TextAlign.center, style: const TextStyle(color: AppColors.ink2)),
                    const SizedBox(height: 28),
                    ...children,
                  ]),
                ),
              ),
            ),
          ),
        ),
      );
}
