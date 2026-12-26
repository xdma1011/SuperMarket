import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

typedef Json = Map<String, dynamic>;

/// متابعة بس، بلا أي تعديل. كل رقم بينعرض زي ما إجا من السيرفر: التطبيق ما بيحسب ربح ولا دين.
class HomeScreen extends StatefulWidget {
  final ApiClient api;
  const HomeScreen({super.key, required this.api});
  @override
  State<HomeScreen> createState() => _HomeScreenState();
}

class _HomeScreenState extends State<HomeScreen> {
  int _tab = 0;
  String? _branchId;

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: const Text('إدارة المحل'), actions: [
          IconButton(
              tooltip: 'خروج',
              icon: const Icon(Icons.logout),
              onPressed: () async {
                final ok = await showDialog<bool>(
                    context: context,
                    builder: (context) => AlertDialog(title: const Text('خروج من الحساب؟'), actions: [
                          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('إلغاء')),
                          FilledButton(onPressed: () => Navigator.pop(context, true), child: const Text('خروج')),
                        ]));
                if (ok == true) await widget.api.logout();
              }),
        ]),
        body: SafeArea(
          child: Loader<List<dynamic>>(
            load: () async => [
              (await widget.api.get('/branches', {'pageNumber': 1, 'pageSize': 500}))['items'],
              await widget.api.get('/system/time-settings'),
            ],
            builder: (context, data, _) {
              final branches = (data[0] as List).where((b) => b['isActive'] == true).toList();
              if (branches.isEmpty) return const EmptyState(icon: Icons.store_outlined, title: 'ما في فروع فعّالة');
              final branch = branches.where((b) => b['id'] == (_branchId ?? widget.api.session?.branchId)).firstOrNull ?? branches.first;
              final id = branch['id'] as String;
              final clock = ShopClock.fromJson(data[1]);
              return Center(
                child: ConstrainedBox(
                  constraints: const BoxConstraints(maxWidth: 760),
                  child: Column(children: [
                    if (branches.length > 1 && _tab < 3)
                      Padding(
                        padding: const EdgeInsets.fromLTRB(16, 8, 16, 0),
                        child: DropdownButtonFormField<String>(
                          key: const Key('branch'),
                          initialValue: id,
                          isExpanded: true,
                          decoration: const InputDecoration(labelText: 'الفرع'),
                          items: [for (final b in branches) DropdownMenuItem(value: b['id'], child: Text(b['name'], overflow: TextOverflow.ellipsis))],
                          onChanged: (v) => setState(() => _branchId = v),
                        ),
                      ),
                    Expanded(
                      child: switch (_tab) {
                        0 => SummaryPage(key: ValueKey('s$id'), api: widget.api, branchId: id, clock: clock),
                        1 => ProfitPage(key: ValueKey('p$id'), api: widget.api, branchId: id, clock: clock),
                        2 => PartnersPage(key: ValueKey('r$id'), api: widget.api, branchId: id),
                        3 => DebtsPage(api: widget.api),
                        _ => AlertsPage(api: widget.api, clock: clock),
                      },
                    ),
                  ]),
                ),
              );
            },
          ),
        ),
        bottomNavigationBar: NavigationBar(
          selectedIndex: _tab,
          onDestinationSelected: (i) => setState(() => _tab = i),
          destinations: const [
            NavigationDestination(icon: Icon(Icons.home_outlined), label: 'اليوم'),
            NavigationDestination(icon: Icon(Icons.trending_up), label: 'الربح'),
            NavigationDestination(icon: Icon(Icons.groups_outlined), label: 'الشركاء'),
            NavigationDestination(icon: Icon(Icons.receipt_long_outlined), label: 'الديون'),
            NavigationDestination(icon: Icon(Icons.notifications_outlined), label: 'التنبيهات'),
          ],
        ),
      );
}

/// يوم المحل وشهره من توقيت المحل بالسيرفر، مش من ساعة التلفون.
class ShopClock {
  final DateTime localNow;
  final Duration offset;
  ShopClock.fromJson(Json j)
      : localNow = DateTime.parse('${(j['localNow'] as String).split('Z').first}Z'),
        offset = Duration(minutes: j['currentOffsetMinutes']);
  DateTime get todayStartUtc => DateTime.utc(localNow.year, localNow.month, localNow.day).subtract(offset);
  DateTime get monthStartUtc => DateTime.utc(localNow.year, localNow.month).subtract(offset);
  String show(String utc) => DateTime.parse('${utc.split('Z').first}Z').add(offset).toString().substring(0, 16);
}

String _money(Json j, String key) => Dec.json(j[key]).money;
Color _signed(Object? v) => Dec.json(v).isNegative ? AppColors.red : AppColors.green;

Widget _page(List<Widget> children) => ListView(
    physics: const AlwaysScrollableScrollPhysics(),
    padding: const EdgeInsets.all(16),
    children: [for (final c in children) Padding(padding: const EdgeInsets.only(bottom: 12), child: c)]);

Widget _titled(String title, List<Widget> rows) => Panel(
    child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [Text(title, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700)), const SizedBox(height: 6), ...rows]));

class SummaryPage extends StatelessWidget {
  final ApiClient api;
  final String branchId;
  final ShopClock clock;
  const SummaryPage({super.key, required this.api, required this.branchId, required this.clock});

  Future<Json> _sales(DateTime from) async => (await api.get('/reports/sales/summary', {
        'branchId': branchId,
        'fromUtc': from.toIso8601String(),
        'toUtc': clock.todayStartUtc.add(const Duration(days: 1)).toIso8601String(),
      }))['period'];

  @override
  Widget build(BuildContext context) => Loader<List<dynamic>>(
        load: () => Future.wait<dynamic>([
          _sales(clock.todayStartUtc),
          _sales(clock.monthStartUtc),
          api.get('/cash-closings', {'branchId': branchId, 'pageNumber': 1, 'pageSize': 3}),
        ]),
        builder: (context, d, _) => _page([
          _salesPanel('مبيعات اليوم', d[0]),
          _salesPanel('مبيعات هالشهر', d[1]),
          _titled('آخر تقفيلات الصندوق', [
            if ((d[2]['items'] as List).isEmpty) const Text('لسا ما في تقفيل لهالفرع.'),
            for (final c in d[2]['items'])
              AmountRow('${c['businessDate']} وردية ${c['shiftNumber']}', _money(c, 'variance'),
                  color: Dec.json(c['variance']).isZero ? AppColors.green : AppColors.red),
          ]),
        ]),
      );

  Widget _salesPanel(String title, Json p) => _titled(title, [
        AmountRow('صافي المبيعات', _money(p, 'netRevenue'), strong: true),
        AmountRow('المبيعات', _money(p, 'totalSales')),
        AmountRow('المرتجع', _money(p, 'totalReturnedAmount')),
        AmountRow('عدد الفواتير', '${p['invoiceCount']}'),
      ]);
}

class ProfitPage extends StatefulWidget {
  final ApiClient api;
  final String branchId;
  final ShopClock clock;
  const ProfitPage({super.key, required this.api, required this.branchId, required this.clock});
  @override
  State<ProfitPage> createState() => _ProfitPageState();
}

class _ProfitPageState extends State<ProfitPage> {
  late DateTime _month = DateTime.utc(widget.clock.localNow.year, widget.clock.localNow.month);
  void _move(int by) => setState(() => _month = DateTime.utc(_month.year, _month.month + by));

  @override
  Widget build(BuildContext context) {
    final current = _month.year == widget.clock.localNow.year && _month.month == widget.clock.localNow.month;
    return Column(children: [
      Row(mainAxisAlignment: MainAxisAlignment.center, children: [
        IconButton(tooltip: 'الشهر السابق', onPressed: () => _move(-1), icon: const Icon(Icons.chevron_left)),
        Text('${_month.month} / ${_month.year}', textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w700)),
        IconButton(tooltip: 'الشهر التالي', onPressed: current ? null : () => _move(1), icon: const Icon(Icons.chevron_right)),
      ]),
      Expanded(
        child: Loader<Json>(
          key: ValueKey(_month),
          load: () async => await widget.api.get('/finance/profit-statement', {'branchId': widget.branchId, 'year': _month.year, 'month': _month.month}),
          builder: (context, p, _) {
            final uncosted = (p['itemsExcludedNoCostHistory'] as int) + (p['estimatedCostItemsCount'] as int) + (p['stocktakeMovementsExcludedNoCostHistory'] as int) + (p['wasteMovementsExcludedNoCostHistory'] as int) + (p['complimentaryMovementsExcludedNoCostHistory'] as int);
            return _page([
              if (uncosted > 0) MessageBanner('$uncosted بند تكلفته مقدّرة أو مش معروفة، فالربح تقريبي.', kind: BannerKind.warning),
              _titled('كشف الربح', [
                AmountRow('صافي المبيعات', _money(p, 'netRevenue')),
                AmountRow('تكلفة البضاعة', _money(p, 'costOfGoodsSold')),
                AmountRow('مجمل الربح', _money(p, 'grossProfit'), strong: true),
                for (final e in p['expensesByType']) AmountRow('مصروف: ${e['typeName']}', _money(e, 'amount')),
                AmountRow('مجموع المصاريف', _money(p, 'totalExpenses')),
                AmountRow('زيادة الجرد', _money(p, 'stocktakeSurplusValue')),
                AmountRow('نقص الجرد', _money(p, 'stocktakeShortageValue')),
                AmountRow('التلف', _money(p, 'wasteLossValue')),
                AmountRow('الضيافة', _money(p, 'complimentaryCostValue')),
                if (!Dec.json(p['negativeStockCostCorrection']).isZero) AmountRow('فرق تكلفة بيع بالسالب', _money(p, 'negativeStockCostCorrection')),
                const Divider(),
                AmountRow('صافي الربح', _money(p, 'netProfit'), strong: true, color: _signed(p['netProfit'])),
              ]),
            ]);
          },
        ),
      ),
    ]);
  }
}

class PartnersPage extends StatelessWidget {
  final ApiClient api;
  final String branchId;
  const PartnersPage({super.key, required this.api, required this.branchId});

  @override
  Widget build(BuildContext context) => Loader<List<dynamic>>(
        load: () => Future.wait<dynamic>([
          api.get('/partners', {'branchId': branchId}),
          api.get('/partners/statements', {'branchId': branchId}),
        ]),
        builder: (context, d, _) => _page([
          if ((d[0] as List).isEmpty) const Text('ما في شركاء بهالفرع.'),
          for (final p in d[0])
            _titled('${p['fullName']}${p['isActive'] == true ? '' : ' (موقوف)'}', [
              AmountRow(p['typeTitle'], p['speculativeProfitPercent'] == null ? _money(p, 'capitalBalance') : '${Dec.json(p['speculativeProfitPercent'])}%'),
              AmountRow('أنصبته', _money(p, 'sharesTotal')),
              AmountRow('سحوباته', _money(p, 'withdrawalsTotal')),
              AmountRow('بضاعة بالتكلفة', _money(p, 'atCostDeductedTotal')),
              AmountRow('أعاد استثماره', _money(p, 'reinvestedTotal')),
              AmountRow('رصيده', _money(p, 'currentBalance'), strong: true, color: _signed(p['currentBalance'])),
            ]),
          for (final s in d[1])
            Card(
              child: ListTile(
                title: Text('كشف ${s['month']} / ${s['year']}'),
                subtitle: s['staleSinceUtc'] == null ? null : const Text('قديم: لازم إعادة إصدار', style: TextStyle(color: AppColors.red)),
                trailing: Text(_money(s, 'netProfit'), textDirection: TextDirection.ltr, style: TextStyle(color: _signed(s['netProfit']), fontWeight: FontWeight.w700)),
                onTap: () => Navigator.push(context, MaterialPageRoute<void>(builder: (_) => StatementPage(api: api, id: s['id'], title: 'كشف ${s['month']} / ${s['year']}'))),
              ),
            ),
        ]),
      );
}

class StatementPage extends StatelessWidget {
  final ApiClient api;
  final String id, title;
  const StatementPage({super.key, required this.api, required this.id, required this.title});

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: Text(title)),
        body: SafeArea(
          child: Loader<Json>(
            load: () async => await api.get('/partners/statements/$id'),
            builder: (context, s, _) => _page([
              if (s['staleReason'] != null) MessageBanner('الكشف قديم: ${s['staleReason']}', kind: BannerKind.warning),
              if ((s['uncostedItemsCount'] as int) > 0) MessageBanner('${s['uncostedItemsCount']} بند بلا تكلفة مؤكدة.', kind: BannerKind.warning),
              _titled('الخلاصة', [
                AmountRow('صافي الربح', _money(s, 'netProfit'), strong: true, color: _signed(s['netProfit'])),
                AmountRow('غير موزّع', _money(s, 'unallocatedAmount')),
              ]),
              for (final l in s['lines'])
                _titled(l['partnerName'], [
                  AmountRow(l['typeTitle'], '${Dec.json(l['sharePercent'])}%'),
                  AmountRow('رأس ماله', _money(l, 'capitalBalance')),
                  if (!Dec.json(l['lossCarriedIn']).isZero) AmountRow('خسارة من قبل', _money(l, 'lossCarriedIn')),
                  if (!Dec.json(l['lossCarriedOut']).isZero) AmountRow('خسارة للشهر الجاي', _money(l, 'lossCarriedOut')),
                  AmountRow('نصيبه', _money(l, 'shareAmount'), strong: true, color: _signed(l['shareAmount'])),
                ]),
            ]),
          ),
        ),
      );
}

class DebtsPage extends StatelessWidget {
  final ApiClient api;
  const DebtsPage({super.key, required this.api});

  @override
  Widget build(BuildContext context) => Loader<List<dynamic>>(
        load: () => Future.wait<dynamic>([api.get('/sales/customer-debts'), api.get('/purchase-invoices/supplier-debts')]),
        builder: (context, d, _) => _page([
          _titled('المجموع', [
            AmountRow('إلنا على الزبائن', _money(d[0], 'grandTotalDebt'), strong: true),
            AmountRow('علينا للموردين', _money(d[1], 'grandTotalDebt'), strong: true),
          ]),
          _titled('الزبائن', [
            for (final c in d[0]['customers']) AmountRow('${c['customerName']} (${c['unpaidInvoiceCount']} فاتورة)', _money(c, 'remainingDebt')),
          ]),
          _titled('الموردين', [
            for (final s in d[1]['suppliers']) AmountRow('${s['supplierName']} (${s['unpaidInvoiceCount']} فاتورة)', _money(s, 'remainingDebt')),
          ]),
        ]),
      );
}

class AlertsPage extends StatelessWidget {
  final ApiClient api;
  final ShopClock clock;
  const AlertsPage({super.key, required this.api, required this.clock});

  @override
  Widget build(BuildContext context) => Loader<List<dynamic>>(
        load: () => Future.wait<dynamic>([api.get('/notifications/summary'), api.get('/notifications', {'pageNumber': 1, 'pageSize': 50})]),
        builder: (context, d, _) => _page([
          _titled('غير مقروء', [
            AmountRow('خطير', '${d[0]['unreadCritical']}', color: AppColors.red),
            AmountRow('مهم', '${d[0]['unreadWarning']}', color: AppColors.amber),
            AmountRow('معلومة', '${d[0]['unreadInfo']}'),
          ]),
          for (final n in d[1]['items'])
            Panel(
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(n['title'], style: TextStyle(fontWeight: FontWeight.w700, color: n['severity'] == 'Critical' ? AppColors.red : AppColors.ink)),
                const SizedBox(height: 4),
                Text(n['message'], maxLines: 6, overflow: TextOverflow.ellipsis),
                const SizedBox(height: 4),
                Text(clock.show(n['createdAtUtc']), textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
              ]),
            ),
        ]),
      );
}
