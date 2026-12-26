import 'package:flutter/material.dart';
import 'package:provider/provider.dart';
import 'providers/auth_provider.dart';
import 'providers/branch_provider.dart';
import 'providers/cart_provider.dart';
import 'screens/auth/phone_entry_screen.dart';
import 'screens/splash_screen.dart';
import 'services/api_client.dart';
import 'theme/app_theme.dart';
import 'theme/arabic_labels.dart';

void main() {
  runApp(const SupermarketCustomerApp());
}

class SupermarketCustomerApp extends StatefulWidget {
  const SupermarketCustomerApp({super.key});

  @override
  State<SupermarketCustomerApp> createState() => _SupermarketCustomerAppState();
}

class _SupermarketCustomerAppState extends State<SupermarketCustomerApp> {
  final _navigatorKey = GlobalKey<NavigatorState>();
  final _auth = AuthProvider();

  @override
  void initState() {
    super.initState();
    ApiClient.instance.onSessionExpired = _onSessionExpired;
  }

  /// السيرفر رفض هوية الزبون (توكن منتهي): طلعة وحدة لشاشة الدخول، والسلة بتضل مكانها ليكمّل بعد ما يدخل.
  Future<void> _onSessionExpired() async {
    if (!_auth.isLoggedIn) return;
    await _auth.logout();
    _navigatorKey.currentState?.pushAndRemoveUntil(
      MaterialPageRoute(builder: (_) => const PhoneEntryScreen(notice: 'انتهت جلستك. ادخل مرة تانية وسلتك محفوظة.')),
      (route) => false,
    );
  }

  @override
  void dispose() {
    ApiClient.instance.onSessionExpired = null;
    _auth.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return MultiProvider(
      providers: [
        ChangeNotifierProvider.value(value: _auth),
        ChangeNotifierProvider(create: (_) => BranchProvider()),
        ChangeNotifierProvider(create: (_) => CartProvider()),
      ],
      child: MaterialApp(
        title: 'تطبيق الطلبات',
        debugShowCheckedModeBanner: false,
        navigatorKey: _navigatorKey,
        theme: buildAppTheme(),
        localizationsDelegates: const [ArabicLabels.delegate],
        builder: (context, child) => Directionality(textDirection: TextDirection.rtl, child: child!),
        home: const SplashScreen(),
      ),
    );
  }
}
