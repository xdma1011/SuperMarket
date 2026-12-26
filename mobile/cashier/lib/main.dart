import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import 'screens/home_screen.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  runApp(CashierMobileApp(api: ApiClient(appType: 'Cashier', clientName: 'CashierMobile')));
}

class CashierMobileApp extends StatefulWidget {
  final ApiClient api;
  const CashierMobileApp({super.key, required this.api});
  @override
  State<CashierMobileApp> createState() => _CashierMobileAppState();
}

class _CashierMobileAppState extends State<CashierMobileApp> {
  late final _restored = widget.api.restore();

  @override
  Widget build(BuildContext context) => SpktApp(
        title: 'الكاشير',
        home: FutureBuilder(
          future: _restored,
          builder: (context, snapshot) => snapshot.connectionState != ConnectionState.done
              ? const Scaffold(body: Center(child: CircularProgressIndicator()))
              : ListenableBuilder(
                  listenable: widget.api,
                  builder: (context, _) {
                    final session = widget.api.session;
                    if (session == null) return LoginScreen(api: widget.api, title: 'الكاشير', icon: Icons.point_of_sale);
                    if (session.branchId == null) {
                      return Scaffold(
                          body: Column(children: [
                        const Expanded(child: EmptyState(icon: Icons.store_outlined, title: 'حسابك مش مربوط بفرع', message: 'راجع الإدارة.')),
                        TextButton(onPressed: widget.api.logout, child: const Text('خروج')),
                      ]));
                    }
                    // مفتاح بالمستخدم والفرع: دخول كاشير تاني = بيانات جديدة، والتجديد العادي للتوكن ما بيفضّي السلة.
                    return HomeScreen(key: ValueKey('${session.userId}/${session.branchId}'), api: widget.api);
                  }),
        ),
      );
}
