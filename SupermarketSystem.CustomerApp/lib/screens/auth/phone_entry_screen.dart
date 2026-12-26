import 'package:flutter/material.dart';
import 'package:url_launcher/url_launcher.dart';
import '../../services/auth_service.dart';
import '../../theme/app_theme.dart';
import '../../utils/formatting.dart';
import '../../widgets/app_widgets.dart';
import 'auth_scaffold.dart';
import 'otp_verify_screen.dart';

/// خطوة 1 من تسجيل الدخول - رقم الهاتف. يطابق تدفق
/// CustomerAuthEndpoints.cs بالضبط: لو الرقم مش مربوط بتلغرام بعد، يطلع
/// رابط فتح البوت (deep link) بدل ما يرسل كود مباشرة.
class PhoneEntryScreen extends StatefulWidget {
  /// سبب رجوع الزبون لهون (مثلًا انتهت الجلسة).
  final String? notice;
  const PhoneEntryScreen({super.key, this.notice});

  @override
  State<PhoneEntryScreen> createState() => _PhoneEntryScreenState();
}

class _PhoneEntryScreenState extends State<PhoneEntryScreen> {
  final _phoneController = TextEditingController();
  bool _loading = false;
  String? _error;
  String? _telegramDeepLink;

  @override
  void dispose() {
    _phoneController.dispose();
    super.dispose();
  }

  Future<void> _requestOtp() async {
    final phone = jordanMobile(_phoneController.text);
    if (phone == null) {
      setState(() => _error = 'اكتب رقم موبايل صحيح، مثلًا 0791234567.');
      return;
    }

    setState(() {
      _loading = true;
      _error = null;
      _telegramDeepLink = null;
    });

    try {
      final result = await AuthService.instance.requestOtp(phone);
      if (!mounted) return;

      if (result.telegramLinked) {
        setState(() => _loading = false);
        Navigator.of(context).push(MaterialPageRoute(builder: (_) => OtpVerifyScreen(phone: phone)));
        return;
      }

      setState(() {
        _telegramDeepLink = result.telegramDeepLink;
        // بلا رابط (بوت تلغرام مش مضبوط بإعدادات المحل): قبل كانت الشاشة توقف بلا ولا كلمة - انمسك باختبار التكامل 9/10/2026.
        if (result.telegramDeepLink == null) {
          _error = 'الدخول برقم الهاتف مش متاح حاليًا (تلغرام المحل مش مضبوط). تواصل مع المحل.';
        }
        _loading = false;
      });
    } catch (e) {
      if (!mounted) return;
      setState(() {
        _error = errorText(e, 'تعذّر الاتصال بالسيرفر، تأكد من اتصالك بالإنترنت.');
        _loading = false;
      });
    }
  }

  @override
  Widget build(BuildContext context) => AuthScaffold(
        icon: Icons.shopping_cart_outlined,
        title: 'أهلًا وسهلًا',
        subtitle: 'اكتب رقم موبايلك وبنبعتلك كود الدخول على تلغرام.',
        children: [
          if (widget.notice != null) ...[
            Container(
              padding: const EdgeInsets.all(12),
              decoration: BoxDecoration(color: AppColors.amberSoft, borderRadius: BorderRadius.circular(12)),
              child: Text(widget.notice!, style: const TextStyle(color: AppColors.amber, height: 1.5)),
            ),
            const SizedBox(height: 16),
          ],
          const Text('رقم الموبايل', style: TextStyle(fontWeight: FontWeight.w700)),
          const SizedBox(height: 8),
          TextField(
            controller: _phoneController,
            keyboardType: TextInputType.phone,
            textDirection: TextDirection.ltr,
            autofillHints: const [AutofillHints.telephoneNumber],
            style: const TextStyle(fontSize: 20, letterSpacing: 1.5),
            decoration: const InputDecoration(hintText: '079 123 4567', hintTextDirection: TextDirection.ltr, prefixIcon: Icon(Icons.phone_android)),
            onSubmitted: (_) => _loading ? null : _requestOtp(),
          ),
          if (_error != null) ...[const SizedBox(height: 16), ErrorBanner(_error!)],
          if (_telegramDeepLink != null) ...[
            const SizedBox(height: 16),
            Panel(
              child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                const Text('خطوة وحدة لأول مرة', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                const SizedBox(height: 6),
                const Text('افتح بوت المحل على تلغرام، اضغط "مشاركة رقمي"، وارجع هون واطلب الكود.',
                    style: TextStyle(color: AppColors.ink2, height: 1.6)),
                const SizedBox(height: 14),
                OutlinedButton.icon(
                  icon: const Icon(Icons.telegram),
                  label: const Text('افتح تلغرام'),
                  onPressed: () => launchUrl(Uri.parse(_telegramDeepLink!), mode: LaunchMode.externalApplication),
                ),
              ]),
            ),
          ],
          const SizedBox(height: 24),
          LoadingButton(label: 'ابعتلي الكود', loading: _loading, onPressed: _requestOtp),
        ],
      );
}
