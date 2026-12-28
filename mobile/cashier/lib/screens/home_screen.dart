import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import 'closing_screen.dart';
import 'invoice_search_screen.dart';
import 'orders_screen.dart';
import 'partner_screen.dart';
import 'payment_change_screen.dart';
import 'pending_screen.dart';
import 'return_screen.dart';
import 'sale_screen.dart';
import 'settings_screen.dart';
import 'upload_screen.dart';
import 'void_screen.dart';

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
        content: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text(waiting == 0
            ? 'لو في سلة مفتوحة بتنحفظ بالمعلّقة.'
            : 'فيه $waiting بيعة لسا ما وصلت للسيرفر. بتضل محفوظة على هالجهاز وبتنبعت لما حدا يدخل عليه.'),
          FingerprintSwitch(api: widget.api),
        ]),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('إلغاء')),
          FilledButton(onPressed: () => Navigator.pop(context, true), child: const Text('خروج')),
        ],
      ),
    );
    if (ok == true) await widget.api.logout();
  }

  /// (الاسم، الأيقونة، أيقونة المختار). أول أربعة بيبينوا بشريط التلفون، والباقي تحت "المزيد".
  static const _pages = [
    ('بيع', Icons.shopping_cart_outlined, Icons.shopping_cart),
    ('إرجاع', Icons.assignment_return_outlined, Icons.assignment_return),
    ('بالانتظار', Icons.cloud_upload_outlined, Icons.cloud_upload),
    ('التقفيل', Icons.lock_outline, Icons.lock),
    ('طلبات الزباين', Icons.shopping_bag_outlined, Icons.shopping_bag),
    ('إلغاء فاتورة', Icons.block_outlined, Icons.block),
    ('تغيير الدفع', Icons.swap_horiz, Icons.swap_horiz),
    ('بحث بالوقت', Icons.manage_search, Icons.manage_search),
    ('سحب شريك', Icons.handshake_outlined, Icons.handshake),
    ('فاتورة مورد', Icons.document_scanner_outlined, Icons.document_scanner),
    ('الطابعة', Icons.print_outlined, Icons.print),
  ];
  static const _onBar = 4, _orders = 4;
  static final _more = _pages.length;

  /// الشاشة بتنبني أول ما تنفتح، وبتضل: التنقل ما بيفضّي سلة ولا نموذج نص معبّى.
  final _opened = <int>{0};

  void _go(int tab) => setState(() {
        _tab = tab;
        _opened.add(tab);
      });

  Widget _page(int i) => switch (i) {
        0 => SaleScreen(store: _store, active: _tab == 0),
        1 => ReturnScreen(store: _store),
        2 => PendingScreen(store: _store),
        3 => ClosingScreen(store: _store),
        _orders => OrdersScreen(store: _store),
        5 => VoidScreen(store: _store),
        6 => PaymentChangeScreen(store: _store),
        7 => InvoiceSearchScreen(store: _store),
        8 => PartnerScreen(store: _store),
        9 => UploadScreen(store: _store),
        10 => SettingsScreen(store: _store),
        _ => _moreGrid(),
      };

  Pill get _status => Pill(_store.syncing ? 'جارٍ المزامنة' : (_store.online ? 'متصل' : 'بلا نت'),
      tone: _store.online ? Tone.green : Tone.amber, icon: _store.online ? Icons.cloud_done_outlined : Icons.cloud_off_outlined);

  @override
  Widget build(BuildContext context) => ListenableBuilder(
        listenable: _store,
        builder: (context, _) => LayoutBuilder(builder: (context, box) {
          final wide = box.maxWidth >= 960;
          final name = widget.api.session?.fullName ?? '';
          if (wide && _tab == _more) _tab = 0;
          final body = Column(children: [
            if (_startError != null) Padding(padding: const EdgeInsets.all(12), child: MessageBanner(_startError!)),
            if (_store.newOrders.isNotEmpty && _tab != _orders) _newOrderBar(),
            Expanded(child: IndexedStack(index: _tab, children: [for (var i = 0; i <= _more; i++) _opened.contains(i) || i == _tab ? _page(i) : const SizedBox()])),
          ]);
          if (wide) return Scaffold(body: SafeArea(child: Row(children: [_rail(name, short: box.maxHeight < 760, slim: box.maxWidth < 1200), Expanded(child: body)])));
          return Scaffold(
            appBar: AppBar(
              title: Text(_tab == 0 || _tab == _more ? name : _pages[_tab].$1, overflow: TextOverflow.ellipsis),
              actions: [
                Center(child: _status),
                IconButton(tooltip: 'مزامنة الآن', onPressed: _store.syncing ? null : _store.sync, icon: const Icon(Icons.sync)),
                IconButton(tooltip: 'خروج', onPressed: _logout, icon: const Icon(Icons.logout)),
              ],
            ),
            body: SafeArea(child: body),
            bottomNavigationBar: NavigationBar(
              selectedIndex: _tab < _onBar ? _tab : _onBar,
              onDestinationSelected: (i) => _go(i < _onBar ? i : _more),
              destinations: [
                for (final (i, p) in _pages.take(_onBar).indexed) NavigationDestination(icon: _badge(i, Icon(p.$2)), selectedIcon: _badge(i, Icon(p.$3)), label: p.$1),
                NavigationDestination(icon: _badge(_orders, const Icon(Icons.apps)), label: 'المزيد'),
              ],
            ),
          );
        }),
      );

  Widget _badge(int page, Widget icon) {
    final count = switch (page) { 2 => _store.pending.length, _orders => _store.newOrders.length, _ => 0 };
    return Badge(isLabelVisible: count > 0, label: Text('$count'), child: icon);
  }

  /// فوق أي شاشة: طلب الزبون ما بيستنى الكاشير يفتح القائمة.
  Widget _newOrderBar() {
    final waiting = _store.newOrders;
    return Material(
      color: AppColors.red,
      child: InkWell(
        key: const Key('newOrders'),
        onTap: () => _go(_orders),
        child: Padding(
          padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
          child: Row(children: [
            const Icon(Icons.notifications_active, color: Colors.white),
            const SizedBox(width: 12),
            Expanded(
                child: Text(waiting.length == 1 ? 'طلب جديد من ${waiting.single['customerName']}' : '${waiting.length} طلبات جديدة بتستنى',
                    maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w700))),
            const Text('افتح', style: TextStyle(color: Colors.white, fontWeight: FontWeight.w700)),
            const Icon(Icons.chevron_right, color: Colors.white),
          ]),
        ),
      ),
    );
  }

  Widget _moreGrid() => GridView(
        padding: const EdgeInsets.all(16),
        gridDelegate: SliverGridDelegateWithMaxCrossAxisExtent(maxCrossAxisExtent: 220, mainAxisExtent: 96 + 34 * MediaQuery.textScalerOf(context).scale(1), mainAxisSpacing: 12, crossAxisSpacing: 12),
        children: [
          for (var i = _onBar; i < _pages.length; i++)
            Card(
              clipBehavior: Clip.antiAlias,
              child: InkWell(
                key: Key('page-$i'),
                onTap: () => _go(i),
                child: Column(mainAxisAlignment: MainAxisAlignment.center, children: [
                  _badge(i, IconTile(_pages[i].$2, size: 50)),
                  const SizedBox(height: 10),
                  Text(_pages[i].$1, style: const TextStyle(fontWeight: FontWeight.w700)),
                ]),
              ),
            ),
        ],
      );

  /// الشريط الجانبي على الكمبيوتر: كل الشاشات بكبسة، والحالة تحت.
  Widget _rail(String name, {required bool short, required bool slim}) => Container(
        width: slim ? 76 : 212,
        decoration: const BoxDecoration(gradient: LinearGradient(begin: Alignment.topCenter, end: Alignment.bottomCenter, colors: [Color(0xFF33261F), Color(0xFF1C1510)])),
        padding: const EdgeInsets.all(12),
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Padding(
            padding: EdgeInsets.fromLTRB(slim ? 5 : 6, short ? 4 : 10, slim ? 5 : 6, short ? 8 : 18),
            child: Row(children: [
              Container(
                width: 42,
                height: 42,
                decoration: BoxDecoration(gradient: const LinearGradient(colors: HeroCard.brand), borderRadius: BorderRadius.circular(13)),
                child: const Icon(Icons.point_of_sale, color: Colors.white, size: 23),
              ),
              if (!slim) const SizedBox(width: 10),
              if (!slim) Expanded(
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text(_store.shopName ?? 'الكاشير', maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(color: Colors.white, fontSize: 16, fontWeight: FontWeight.w700)),
                  Text(name, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(color: Color(0xFFCDBFB2), fontSize: 13)),
                ]),
              ),
            ]),
          ),
          Expanded(
            child: SingleChildScrollView(
              child: Column(children: [
                for (final (i, p) in _pages.indexed) ...[
                  if (i == _onBar) const Padding(padding: EdgeInsets.symmetric(vertical: 8, horizontal: 10), child: Divider(color: Color(0xFF4A3A30))),
                  _railItem(i, p, short: short, slim: slim),
                ],
              ]),
            ),
          ),
          const SizedBox(height: 8),
          if (slim) ...[
            Tooltip(message: _store.online ? 'متصل' : 'بلا نت', child: Icon(_store.online ? Icons.cloud_done_outlined : Icons.cloud_off_outlined, color: _store.online ? const Color(0xFF8BE0A8) : const Color(0xFFFFD27A))),
            IconButton(tooltip: 'مزامنة', onPressed: _store.syncing ? null : _store.sync, icon: const Icon(Icons.sync, color: Color(0xFFCDBFB2), size: 21)),
            IconButton(tooltip: 'خروج', onPressed: _logout, icon: const Icon(Icons.logout, color: Color(0xFFCDBFB2), size: 21)),
          ] else ...[
          Align(alignment: AlignmentDirectional.centerStart, child: _status),
          const SizedBox(height: 6),
          Row(children: [
            Expanded(
                child: TextButton.icon(
                    style: TextButton.styleFrom(foregroundColor: const Color(0xFFCDBFB2), alignment: AlignmentDirectional.centerStart),
                    onPressed: _store.syncing ? null : _store.sync,
                    icon: const Icon(Icons.sync, size: 20),
                    label: const Text('مزامنة'))),
            IconButton(tooltip: 'خروج', onPressed: _logout, icon: const Icon(Icons.logout, color: Color(0xFFCDBFB2), size: 21)),
          ]),
          ],
        ]),
      );

  Widget _railItem(int i, (String, IconData, IconData) p, {required bool short, required bool slim}) {
    final selected = _tab == i;
    return Padding(
      padding: const EdgeInsets.only(bottom: 4),
      child: Semantics(
        selected: selected,
        child: Material(
          color: selected ? AppColors.accent : Colors.transparent,
          borderRadius: BorderRadius.circular(13),
          clipBehavior: Clip.antiAlias,
          child: InkWell(
            key: Key('page-$i'),
            hoverColor: Colors.white.withAlpha(18),
            onTap: () => _go(i),
            child: Tooltip(
              message: slim ? p.$1 : '',
              child: Padding(
              padding: EdgeInsets.symmetric(horizontal: slim ? 15 : 12, vertical: short ? 7 : 11),
              child: Row(children: [
                _badge(i, Icon(selected ? p.$3 : p.$2, size: 22, color: selected ? Colors.white : const Color(0xFFCDBFB2))),
                if (!slim) const SizedBox(width: 12),
                if (!slim) Expanded(child: Text(p.$1, style: TextStyle(fontSize: 15, color: selected ? Colors.white : const Color(0xFFE9DED3), fontWeight: selected ? FontWeight.w700 : FontWeight.w400))),
              ]),
            )),
          ),
        ),
      ),
    );
  }
}
