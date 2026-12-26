import 'dart:async';
import 'package:flutter/material.dart';
import 'package:provider/provider.dart';
import '../../providers/auth_provider.dart';
import '../../providers/branch_provider.dart';
import '../../services/auth_service.dart';
import '../../utils/formatting.dart';
import '../../widgets/app_widgets.dart';
import '../home_shell.dart';
import 'auth_scaffold.dart';
import 'branch_select_screen.dart';

class OtpVerifyScreen extends StatefulWidget {
  final String phone;
  const OtpVerifyScreen({super.key, required this.phone});

  @override
  State<OtpVerifyScreen> createState() => _OtpVerifyScreenState();
}

class _OtpVerifyScreenState extends State<OtpVerifyScreen> {
  static const _codeLength = 6;
  static const _resendSeconds = 60;

  final _codeController = TextEditingController();
  Timer? _timer;
  int _secondsLeft = _resendSeconds;
  bool _loading = false;
  String? _error;

  @override
  void initState() {
    super.initState();
    _startCountdown();
  }

  @override
  void dispose() {
    _timer?.cancel();
    _codeController.dispose();
    super.dispose();
  }

  void _startCountdown() {
    _timer?.cancel();
    _secondsLeft = _resendSeconds;
    _timer = Timer.periodic(const Duration(seconds: 1), (t) {
      if (_secondsLeft <= 1) t.cancel();
      setState(() => _secondsLeft--);
    });
  }

  Future<void> _resend() async {
    setState(() => _error = null);
    try {
      await AuthService.instance.requestOtp(widget.phone);
      if (!mounted) return;
      setState(_startCountdown);
      ScaffoldMessenger.of(context).showSnackBar(const SnackBar(content: Text('بعتنالك كود جديد على تلغرام.')));
    } catch (e) {
      if (mounted) setState(() => _error = errorText(e, 'ما قدرنا نبعت كود جديد.'));
    }
  }

  Future<void> _verify() async {
    if (_loading) return;
    final code = latinDigits(_codeController.text).replaceAll(RegExp(r'\D'), '');
    if (code.length != _codeLength) {
      setState(() => _error = 'الكود $_codeLength أرقام.');
      return;
    }

    setState(() {
      _loading = true;
      _error = null;
    });

    try {
      await AuthService.instance.verifyOtp(phone: widget.phone, code: code);
      if (!mounted) return;
      await context.read<AuthProvider>().onLoggedIn();
      if (!mounted) return;

      final hasBranch = context.read<BranchProvider>().hasBranch;
      Navigator.of(context).pushAndRemoveUntil(
        MaterialPageRoute(builder: (_) => hasBranch ? const HomeShell() : const BranchSelectScreen()),
        (route) => false,
      );
    } catch (e) {
      if (!mounted) return;
      setState(() {
        _error = errorText(e, 'تعذّر الاتصال بالسيرفر.');
        _loading = false;
      });
    }
  }

  @override
  Widget build(BuildContext context) => AuthScaffold(
        icon: Icons.mark_chat_read_outlined,
        title: 'اكتب الكود',
        // \u2066..\u2069: الرقم بيضل بترتيبه جوّا الجملة العربية.
        subtitle: 'بعتناه على تلغرام للرقم \u2066${widget.phone}\u2069.',
        children: [
          TextField(
            controller: _codeController,
            autofocus: true,
            keyboardType: TextInputType.number,
            autofillHints: const [AutofillHints.oneTimeCode],
            textAlign: TextAlign.center,
            textDirection: TextDirection.ltr,
            maxLength: _codeLength,
            style: const TextStyle(fontSize: 28, letterSpacing: 10, fontWeight: FontWeight.w700),
            decoration: const InputDecoration(counterText: '', hintText: '••••••'),
            onChanged: (value) {
              if (value.length == _codeLength) _verify();
            },
            onSubmitted: (_) => _verify(),
          ),
          if (_error != null) ...[const SizedBox(height: 16), ErrorBanner(_error!)],
          const SizedBox(height: 24),
          LoadingButton(label: 'دخول', loading: _loading, onPressed: _verify),
          const SizedBox(height: 8),
          TextButton(
            onPressed: _secondsLeft > 0 || _loading ? null : _resend,
            child: Text(_secondsLeft > 0 ? 'ما وصلك؟ بتقدر تطلب كود جديد بعد $_secondsLeft ثانية' : 'ابعتلي كود جديد'),
          ),
        ],
      );
}
