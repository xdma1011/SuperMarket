import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../shop_clock.dart';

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

  static const _uncostedKeys = [
    'itemsExcludedNoCostHistory', 'estimatedCostItemsCount', 'stocktakeMovementsExcludedNoCostHistory', //
    'wasteMovementsExcludedNoCostHistory', 'complimentaryMovementsExcludedNoCostHistory',
  ];

  @override
  Widget build(BuildContext context) {
    final current = _month.year == widget.clock.localNow.year && _month.month == widget.clock.localNow.month;
    return Column(children: [
      Padding(
        padding: const EdgeInsets.fromLTRB(16, 4, 16, 0),
        child: Card(
          child: Row(children: [
            // chevron_left/right بينقلبوا لحالهم بالعربي: السابق عاليمين.
            IconButton(tooltip: 'الشهر السابق', onPressed: () => _move(-1), icon: const Icon(Icons.chevron_left)),
            Expanded(child: Text('${monthName(_month.month)} ${_month.year}', textAlign: TextAlign.center, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700))),
            IconButton(tooltip: 'الشهر التالي', onPressed: current ? null : () => _move(1), icon: const Icon(Icons.chevron_right)),
          ]),
        ),
      ),
      Expanded(
        child: Loader<Json>(
          key: ValueKey(_month),
          load: () async => await widget.api.get('/finance/profit-statement', {'branchId': widget.branchId, 'year': _month.year, 'month': _month.month}),
          builder: (context, p, _) => _statement(p),
        ),
      ),
    ]);
  }

  Widget _statement(Json p) {
    final uncosted = _uncostedKeys.fold<int>(0, (n, k) => n + (p[k] as int));
    final revenue = Dec.json(p['netRevenue']);
    final correction = Dec.json(p['negativeStockCostCorrection']);
    final out = [
      ('تكلفة البضاعة', Dec.json(p['costOfGoodsSold']), Icons.inventory_2_outlined),
      for (final e in p['expensesByType']) ('${e['typeName']}', Dec.json(e['amount']), Icons.receipt_outlined),
      ('التلف', Dec.json(p['wasteLossValue']), Icons.delete_outline),
      ('الضيافة', Dec.json(p['complimentaryCostValue']), Icons.local_cafe_outlined),
      ('نقص الجرد', Dec.json(p['stocktakeShortageValue']), Icons.fact_check_outlined),
      if (correction.isPositive) ('فرق تكلفة بيع بالسالب', correction, Icons.sync_problem),
    ].where((r) => !r.$2.isZero);
    final inn = [
      ('زيادة الجرد', Dec.json(p['stocktakeSurplusValue']), Icons.fact_check_outlined),
      if (correction.isNegative) ('فرق تكلفة بيع بالسالب', -correction, Icons.sync_problem),
    ].where((r) => !r.$2.isZero);
    return page([
      if (uncosted > 0) MessageBanner('$uncosted بند تكلفته مقدّرة أو مش معروفة، فالربح تقريبي.', kind: BannerKind.warning),
      HeroCard(
        label: Dec.json(p['netProfit']).isNegative ? 'خسارة الشهر' : 'صافي ربح الشهر',
        value: money(p, 'netProfit'),
        colors: heroFor(p['netProfit']),
        footer: HeroFacts([('مجمل الربح', money(p, 'grossProfit')), ('المصاريف', money(p, 'totalExpenses'))]),
      ),
      const SectionTitle('وين راحت المبيعات؟'),
      Panel(
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          AmountRow('صافي المبيعات', revenue.money, strong: true),
          const SizedBox(height: 4),
          for (final (label, amount, icon) in out) _line(label, amount, icon, revenue, minus: true),
          for (final (label, amount, icon) in inn) _line(label, amount, icon, revenue, minus: false),
          const Divider(height: 24),
          AmountRow('صافي الربح', money(p, 'netProfit'), strong: true, color: signed(p['netProfit'])),
        ]),
      ),
    ]);
  }

  Widget _line(String label, Dec amount, IconData icon, Dec revenue, {required bool minus}) {
    final tone = minus ? Tone.red : Tone.green;
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 8),
      child: Row(children: [
        IconTile(icon, tone: minus ? Tone.plain : Tone.green, size: 36),
        const SizedBox(width: 12),
        Expanded(
          child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            Row(children: [
              Expanded(child: Text(label)),
              const SizedBox(width: 8),
              Amount('${minus ? '-' : '+'}${amount.money}', color: tone.color, size: 14.5),
            ]),
            const SizedBox(height: 6),
            RatioBar(drawRatio(amount, revenue), color: minus ? const Color(0xFFD98A6A) : AppColors.green),
          ]),
        ),
      ]),
    );
  }
}
