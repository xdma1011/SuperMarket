import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import 'closing_screen.dart';
import 'pending_screen.dart';
import 'return_screen.dart';
import 'sale_screen.dart';

class HomeScreen extends StatefulWidget {
  final ApiClient api;
  const HomeScreen({super.key, required this.api});
  @override
  State<HomeScreen> createState() => _HomeScreenState();
}

class _HomeScreenState extends State<HomeScreen> {
  late final _store = CashierStore(widget.api);
  int _tab = 0;
  String? _startError;

  @override
  void initState() {
    super.initState();
    _store.start().catchError((Object e) {
      if (mounted) setState(() => _startError = 'بيانات الجهاز ما انقرأت. لا تبيع قبل ما تراجع الإدارة.');
    });
  }

  @override
  void dispose() {
    _store.dispose();
    super.dispose();
  }

  Future<void> _logout() async {
    final waiting = _store.pending.length;
    final ok = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('خروج؟'),
        content: Text(waiting == 0
            ? 'السلة الحالية بتنمسح.'
            : 'فيه $waiting بيعة لسا ما وصلت للسيرفر. بتضل محفوظة على هالجهاز وبتنبعت لما حدا يدخل عليه.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('إلغاء')),
          FilledButton(onPressed: () => Navigator.pop(context, true), child: const Text('خروج')),
        ],
      ),
    );
    if (ok == true) await widget.api.logout();
  }

  @override
  Widget build(BuildContext context) => ListenableBuilder(
        listenable: _store,
        builder: (context, _) {
          final waiting = _store.pending.length;
          return Scaffold(
            appBar: AppBar(
              title: Text(widget.api.session?.fullName ?? '', overflow: TextOverflow.ellipsis),
              actions: [
                Center(
                  child: Pill(_store.syncing ? 'جارٍ المزامنة' : (_store.online ? 'متصل' : 'بلا نت'),
                      tone: _store.online ? Tone.green : Tone.amber, icon: _store.online ? Icons.cloud_done_outlined : Icons.cloud_off_outlined),
                ),
                IconButton(tooltip: 'مزامنة الآن', onPressed: _store.syncing ? null : _store.sync, icon: const Icon(Icons.sync)),
                IconButton(tooltip: 'خروج', onPressed: _logout, icon: const Icon(Icons.logout)),
              ],
            ),
            body: SafeArea(
              child: Column(children: [
                if (_startError != null) Padding(padding: const EdgeInsets.all(12), child: MessageBanner(_startError!)),
                Expanded(
                  // IndexedStack: التنقل بين الصفحات ما بيفضّي السلة.
                  child: IndexedStack(index: _tab, children: [
                    SaleScreen(store: _store),
                    ReturnScreen(store: _store),
                    PendingScreen(store: _store),
                    ClosingScreen(store: _store),
                  ]),
                ),
              ]),
            ),
            bottomNavigationBar: NavigationBar(
              selectedIndex: _tab,
              onDestinationSelected: (i) => setState(() => _tab = i),
              destinations: [
                const NavigationDestination(icon: Icon(Icons.shopping_cart_outlined), selectedIcon: Icon(Icons.shopping_cart), label: 'بيع'),
                const NavigationDestination(icon: Icon(Icons.assignment_return_outlined), selectedIcon: Icon(Icons.assignment_return), label: 'إرجاع'),
                NavigationDestination(icon: Badge(isLabelVisible: waiting > 0, label: Text('$waiting'), child: const Icon(Icons.cloud_upload_outlined)), label: 'المعلّقة'),
                const NavigationDestination(icon: Icon(Icons.lock_outline), selectedIcon: Icon(Icons.lock), label: 'التقفيل'),
              ],
            ),
          );
        },
      );
}
