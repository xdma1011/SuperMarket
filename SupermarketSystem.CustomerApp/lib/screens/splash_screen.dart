import 'package:flutter/material.dart';
import 'package:provider/provider.dart';
import '../providers/auth_provider.dart';
import '../providers/branch_provider.dart';
import '../theme/app_theme.dart';
import 'auth/branch_select_screen.dart';
import 'auth/phone_entry_screen.dart';
import 'home_shell.dart';

/// يقرر شاشة البداية: تسجيل دخول → اختيار فرع → المتجر، بالترتيب - كل
/// خطوة تُقرأ من التخزين الآمن المحلي (SecureStorageService)، بلا نداء
/// سيرفر إضافي لمجرد معرفة "وين نروّح المستخدم".
class SplashScreen extends StatefulWidget {
  const SplashScreen({super.key});

  @override
  State<SplashScreen> createState() => _SplashScreenState();
}

class _SplashScreenState extends State<SplashScreen> {
  @override
  void initState() {
    super.initState();
    _decideNextScreen();
  }

  Future<void> _decideNextScreen() async {
    final auth = context.read<AuthProvider>();
    final branch = context.read<BranchProvider>();

    try {
      await auth.loadSession();
      await branch.loadSaved();
    } catch (_) {
      // تخزين آمن تالف (ترجيع نسخة جهاز/تغيير قفل الشاشة): بنبلّش من الدخول بدل ما التطبيق يعلق على الشعار للأبد.
      await auth.logout().catchError((_) {});
    }

    if (!mounted) return;

    final Widget next = !auth.isLoggedIn
        ? const PhoneEntryScreen()
        : !branch.hasBranch
            ? const BranchSelectScreen()
            : const HomeShell();
    Navigator.of(context).pushReplacement(MaterialPageRoute(builder: (_) => next));
  }

  @override
  Widget build(BuildContext context) => const Scaffold(
        backgroundColor: AppColors.accent,
        body: Center(child: Icon(Icons.shopping_cart_outlined, size: 84, color: Colors.white)),
      );
}
