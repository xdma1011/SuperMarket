import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import 'alert_watch.dart';
import 'pages/alerts_page.dart';
import 'pages/debts_page.dart';
import 'pages/partners_page.dart';
import 'pages/profit_page.dart';
import 'pages/today_page.dart';
import 'shop_clock.dart';

/// متابعة بس: التعديل الوحيد هو «راجعته» على التنبيه. كل رقم بينعرض زي ما إجا من السيرفر: التطبيق ما بيحسب ربح ولا دين.
class HomeScreen extends StatefulWidget {
  final ApiClient api;
  const HomeScreen({super.key, required this.api});
  @override
  State<HomeScreen> createState() => _HomeScreenState();
}

class _HomeScreenState extends State<HomeScreen> {
  static const _alertsTab = 1;
  static const _titles = ['اليوم', 'التنبيهات', 'الربح', 'الشركاء', 'الديون'];
  int _tab = 0;
  int _critical = 0;
  String? _branchId;

  @override
  void initState() {
    super.initState();
    _countCritical();
    AlertWatch.opened.addListener(_openAlerts);
    AlertWatch.start();
  }

  @override
  void dispose() {
    AlertWatch.opened.removeListener(_openAlerts);
    super.dispose();
  }

  void _openAlerts() {
    if (!mounted) return;
    Navigator.popUntil(context, (route) => route.isFirst);
    _go(_alertsTab);
  }

  /// رقم الخطير غير المقروء على الجرس. فشله (أو مستخدم بلا صلاحية تنبيهات) ما بيوقف باقي التطبيق.
  Future<void> _countCritical() async {
    try {
      final s = await widget.api.get('/notifications/summary');
      if (mounted) setState(() => _critical = s['unreadCritical']);
    } catch (e) {
      debugPrint('critical count: $e');
    }
  }

  void _go(int tab) {
    setState(() => _tab = tab);
    _countCritical();
  }

  Future<void> _logout() async {
    final ok = await showDialog<bool>(
        context: context,
        builder: (context) => AlertDialog(title: const Text('خروج من الحساب؟'), content: FingerprintSwitch(api: widget.api), actions: [
              TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('إلغاء')),
              FilledButton(onPressed: () => Navigator.pop(context, true), child: const Text('خروج')),
            ]));
    if (ok != true) return;
    await AlertWatch.stop();
    await widget.api.logout();
  }

  Future<void> _pickBranch(List<dynamic> branches, String current) async {
    final id = await showModalBottomSheet<String>(
      context: context,
      showDragHandle: true,
      isScrollControlled: true,
      backgroundColor: AppColors.surface,
      builder: (context) => SafeArea(
        child: ConstrainedBox(
          constraints: BoxConstraints(maxHeight: MediaQuery.sizeOf(context).height * .7),
          child: ListView(shrinkWrap: true, children: [
            for (final b in branches)
              ListTile(
                leading: IconTile(Icons.storefront, tone: b['id'] == current ? Tone.accent : Tone.plain),
                title: Text(b['name']),
                trailing: b['id'] == current ? const Icon(Icons.check_circle, color: AppColors.accent) : null,
                onTap: () => Navigator.pop(context, b['id'] as String),
              ),
          ]),
        ),
      ),
    );
    if (id != null && mounted) setState(() => _branchId = id);
  }

  @override
  Widget build(BuildContext context) => Loader<List<dynamic>>(
        load: () async => [
          (await widget.api.get('/branches', {'pageNumber': 1, 'pageSize': 500}))['items'],
          await widget.api.get('/system/time-settings'),
        ],
        frame: (context, content, data) {
          final branches = data == null ? const [] : (data[0] as List).where((b) => b['isActive'] == true).toList();
          final branch = _current(branches);
          final perBranch = _tab == 0 || _tab == 2 || _tab == 3;
          return Scaffold(
            appBar: AppBar(
              toolbarHeight: 74,
              title: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(_titles[_tab], style: const TextStyle(height: 1.4)),
                if (branch != null && perBranch)
                  InkWell(
                    key: const Key('branch'),
                    borderRadius: BorderRadius.circular(8),
                    onTap: branches.length > 1 ? () => _pickBranch(branches, branch['id']) : null,
                    child: Row(mainAxisSize: MainAxisSize.min, children: [
                      Flexible(child: Text(branch['name'], overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 13.5, fontWeight: FontWeight.w400, color: AppColors.ink2))),
                      if (branches.length > 1) const Icon(Icons.expand_more, size: 18, color: AppColors.ink2),
                    ]),
                  ),
              ]),
              actions: [IconButton(tooltip: 'خروج', icon: const Icon(Icons.logout), onPressed: _logout), const SizedBox(width: 4)],
            ),
            body: SafeArea(child: content),
            bottomNavigationBar: NavigationBar(
              selectedIndex: _tab,
              onDestinationSelected: _go,
              destinations: [
                const NavigationDestination(icon: Icon(Icons.home_outlined), selectedIcon: Icon(Icons.home), label: 'اليوم'),
                NavigationDestination(icon: _bell(Icons.notifications_outlined), selectedIcon: _bell(Icons.notifications), label: 'التنبيهات'),
                const NavigationDestination(icon: Icon(Icons.bar_chart), label: 'الربح'),
                const NavigationDestination(icon: Icon(Icons.groups_outlined), selectedIcon: Icon(Icons.groups), label: 'الشركاء'),
                const NavigationDestination(icon: Icon(Icons.account_balance_wallet_outlined), selectedIcon: Icon(Icons.account_balance_wallet), label: 'الديون'),
              ],
            ),
          );
        },
        builder: (context, data, _) {
          final branch = _current((data[0] as List).where((b) => b['isActive'] == true).toList());
          if (branch == null) return const EmptyState(icon: Icons.store_outlined, title: 'ما في فروع فعّالة');
          final id = branch['id'] as String;
          final clock = ShopClock.fromJson(data[1]);
          return Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 760),
              child: switch (_tab) {
                0 => TodayPage(key: ValueKey('s$id'), api: widget.api, branchId: id, clock: clock, critical: _critical, onAlerts: () => _go(_alertsTab)),
                1 => AlertsPage(api: widget.api, clock: clock, onReviewed: _countCritical),
                2 => ProfitPage(key: ValueKey('p$id'), api: widget.api, branchId: id, clock: clock),
                3 => PartnersPage(key: ValueKey('r$id'), api: widget.api, branchId: id),
                _ => DebtsPage(api: widget.api),
              },
            ),
          );
        },
      );

  dynamic _current(List<dynamic> branches) => branches.where((b) => b['id'] == (_branchId ?? widget.api.session?.branchId)).firstOrNull ?? branches.firstOrNull;

  Widget _bell(IconData icon) => Badge(isLabelVisible: _critical > 0, label: Text(_critical > 99 ? '99+' : '$_critical'), child: Icon(icon));
}
