import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import 'home_screen.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  runApp(AdminMobileApp(api: ApiClient(appType: 'Admin', clientName: 'AdminMobile')));
}

class AdminMobileApp extends StatelessWidget {
  final ApiClient api;
  const AdminMobileApp({super.key, required this.api});

  @override
  Widget build(BuildContext context) => SpktApp(
        title: 'إدارة المحل',
        home: SessionGate(
          api: api,
          title: 'إدارة المحل',
          icon: Icons.storefront,
          relockAfter: const Duration(minutes: 5),
          builder: (context, session) => HomeScreen(key: ValueKey(session.userId), api: api),
        ),
      );
}
