import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import 'home_screen.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  runApp(AdminMobileApp(api: ApiClient(appType: 'Admin', clientName: 'AdminMobile')));
}

class AdminMobileApp extends StatefulWidget {
  final ApiClient api;
  const AdminMobileApp({super.key, required this.api});
  @override
  State<AdminMobileApp> createState() => _AdminMobileAppState();
}

class _AdminMobileAppState extends State<AdminMobileApp> {
  late final _restored = widget.api.restore();

  @override
  Widget build(BuildContext context) => SpktApp(
        title: 'إدارة المحل',
        home: FutureBuilder(
          future: _restored,
          builder: (context, snapshot) => snapshot.connectionState != ConnectionState.done
              ? const Scaffold(body: Center(child: CircularProgressIndicator()))
              : ListenableBuilder(
                  listenable: widget.api,
                  builder: (context, _) => widget.api.session == null
                      ? LoginScreen(api: widget.api, title: 'إدارة المحل', icon: Icons.storefront)
                      : HomeScreen(key: ValueKey(widget.api.session!.userId), api: widget.api),
                ),
        ),
      );
}
