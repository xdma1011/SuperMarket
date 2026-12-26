import 'package:flutter/material.dart';
import '../../theme/app_theme.dart';
import '../../widgets/app_widgets.dart';

/// هيكل مشترك لشاشتي الدخول: شعار، عنوان، شرح، ومحتوى بيتمرّر (الكيبورد ما بيغطّي الزر).
class AuthScaffold extends StatelessWidget {
  final IconData icon;
  final String title;
  final String subtitle;
  final List<Widget> children;
  const AuthScaffold({super.key, required this.icon, required this.title, required this.subtitle, required this.children});

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: Navigator.of(context).canPop() ? AppBar() : null,
        body: SafeArea(
          child: ContentWidth(
            maxWidth: 460,
            child: ListView(
              padding: const EdgeInsets.fromLTRB(24, 40, 24, 24),
              children: [
                Center(
                  child: Container(
                    width: 84,
                    height: 84,
                    decoration: BoxDecoration(color: AppColors.accent, borderRadius: BorderRadius.circular(24)),
                    child: Icon(icon, size: 42, color: Colors.white),
                  ),
                ),
                const SizedBox(height: 24),
                Text(title, textAlign: TextAlign.center, style: const TextStyle(fontSize: 24, fontWeight: FontWeight.w700)),
                const SizedBox(height: 8),
                Text(subtitle, textAlign: TextAlign.center, style: const TextStyle(color: AppColors.ink2, fontSize: 15, height: 1.6)),
                const SizedBox(height: 32),
                ...children,
              ],
            ),
          ),
        ),
      );
}
