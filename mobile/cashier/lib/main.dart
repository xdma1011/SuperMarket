import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import 'screens/home_screen.dart';
import 'src/cashier_store.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  runApp(CashierMobileApp(api: ApiClient(appType: 'Cashier', clientName: 'CashierMobile')));
}

class CashierMobileApp extends StatelessWidget {
  final ApiClient api;
  const CashierMobileApp({super.key, required this.api});

  @override
  Widget build(BuildContext context) => SpktApp(
        title: 'الكاشير',
        home: SessionGate(
          api: api,
          title: 'الكاشير',
          icon: Icons.point_of_sale,
          waitingCount: () => CashierStore.waitingOn(DeviceStore()),
          onServerChange: () => CashierStore.forgetServer(DeviceStore()),
          builder: (context, session) {
            if (session.branchId == null) {
              return Scaffold(
                  body: Column(children: [
                const Expanded(child: EmptyState(icon: Icons.store_outlined, title: 'حسابك مش مربوط بفرع', message: 'راجع الإدارة.')),
                TextButton(onPressed: api.logout, child: const Text('خروج')),
              ]));
            }
            // مفتاح بالمستخدم والفرع: دخول كاشير تاني = بيانات جديدة، والتجديد العادي للتوكن ما بيفضّي السلة.
            return HomeScreen(key: ValueKey('${session.userId}/${session.branchId}'), api: api);
          },
        ),
      );
}
