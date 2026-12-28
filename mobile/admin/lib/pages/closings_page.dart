import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../shop_clock.dart';

/// بيعات كل كاشير وفروقات تقفيله لنفس الفترة، وتحتهم التقفيلات نفسها. كل رقم من السيرفر.
class ClosingsPage extends StatefulWidget {
  final ApiClient api;
  final String branchId;
  final ShopClock clock;
  const ClosingsPage({super.key, required this.api, required this.branchId, required this.clock});
  @override
  State<ClosingsPage> createState() => _ClosingsPageState();
}

class _ClosingsPageState extends State<ClosingsPage> {
  static const _limit = 60;
  int _period = 0;
  bool _onlyVariance = false;

  DateTime get _from => switch (_period) {
        0 => widget.clock.todayStartUtc,
        1 => widget.clock.todayStartUtc.subtract(const Duration(days: 6)),
        _ => widget.clock.monthStartUtc,
      };

  Future<dynamic> _report(String path) => widget.api.get(path, {
        'branchId': widget.branchId,
        'fromUtc': _from.toIso8601String(),
        'toUtc': widget.clock.todayStartUtc.add(const Duration(days: 1)).toIso8601String(),
        'pageNumber': 1,
        'pageSize': 100,
      });

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: const Text('الكاشيرية والتقفيلات')),
        body: SafeArea(
          child: Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 760),
              child: Column(children: [
                Padding(
                  padding: const EdgeInsets.fromLTRB(16, 12, 16, 0),
                  child: SegmentedButton<int>(
                    segments: const [ButtonSegment(value: 0, label: Text('اليوم')), ButtonSegment(value: 1, label: Text('7 أيام')), ButtonSegment(value: 2, label: Text('الشهر'))],
                    selected: {_period},
                    showSelectedIcon: false,
                    onSelectionChanged: (s) => setState(() => _period = s.first),
                  ),
                ),
                Expanded(
                  child: Loader<List<dynamic>>(
                    key: ValueKey(_period),
                    load: () => Future.wait<dynamic>([
                      _report('/reports/cashiers/best'),
                      _report('/reports/cashiers/variance'),
                      widget.api.get('/cash-closings', {'branchId': widget.branchId, 'pageNumber': 1, 'pageSize': _limit, 'sortDirection': 'desc'}),
                    ]),
                    builder: (context, d, _) => _content(d[0]['items'] as List, d[1]['items'] as List, d[2]['items'] as List),
                  ),
                ),
              ]),
            ),
          ),
        ),
      );

  Widget _content(List sales, List variances, List closings) {
    final sellers = {for (final s in sales) s['cashierUserId']};
    final shown = _onlyVariance ? closings.where((c) => !Dec.json(c['variance']).isZero).toList() : closings;
    return page([
      const SectionTitle('كل كاشير'),
      if (sales.isEmpty && variances.isEmpty) const Panel(child: Text('ما في بيع ولا تقفيل بهالفترة.', textAlign: TextAlign.center)),
      for (final s in sales) _cashier(s['cashierUsername'], s, variances.where((v) => v['userId'] == s['cashierUserId']).firstOrNull),
      // قفّل بلا ما يبيع: فرقه لازم يبين كمان.
      for (final v in variances.where((v) => !sellers.contains(v['userId']))) _cashier(v['username'], null, v),
      SectionTitle('آخر التقفيلات',
          trailing: FilterChip(key: const Key('onlyVariance'), label: const Text('فيها فرق بس'), selected: _onlyVariance, onSelected: (v) => setState(() => _onlyVariance = v))),
      if (shown.isEmpty) const Panel(child: Text('ما في تقفيلات.', textAlign: TextAlign.center)),
      for (final c in shown) _closing(c),
    ]);
  }

  Widget _cashier(String name, Json? sales, Json? variance) => Panel(
        padding: const EdgeInsets.all(14),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            Initial(name),
            const SizedBox(width: 12),
            Expanded(child: Text(name, style: const TextStyle(fontWeight: FontWeight.w700))),
            if (sales != null) Amount(money(sales, 'totalSales'), size: 17),
          ]),
          const SizedBox(height: 8),
          AmountRow('عدد الفواتير', '${sales?['invoiceCount'] ?? 0}'),
          if (variance == null)
            const AmountRow('فرق الصندوق', 'ما قفّل')
          else ...[
            AmountRow('فرق الصندوق', money(variance, 'totalVariance'), color: _toneOf(Dec.json(variance['totalVariance'])).color),
            AmountRow('تقفيلات فيها عجز', '${variance['deficitCount']} / ${variance['closingsCount']}'),
          ],
        ]),
      );

  /// الزيادة أصفر مش أخضر: ممكن تعني بيعات ما انسجّلت.
  static Tone _toneOf(Dec v) => v.isZero ? Tone.green : (v.isNegative ? Tone.red : Tone.amber);

  Widget _closing(Json c) {
    final v = Dec.json(c['variance']), open = Dec.json(c['unexplainedVariance']);
    final tone = _toneOf(v);
    return Panel(
      padding: const EdgeInsets.all(14),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Row(children: [
          Expanded(child: Text('وردية ${c['shiftNumber']} · ${widget.clock.show(c['closedAtUtc'])}', style: const TextStyle(fontWeight: FontWeight.w700))),
          Pill(v.isZero ? 'مطابق' : (v.isNegative ? 'عجز' : 'زيادة'), tone: tone),
        ]),
        const SizedBox(height: 6),
        AmountRow('المتوقع', money(c, 'expectedCash')),
        AmountRow('المعدود', money(c, 'countedCash')),
        if (!v.isZero) AmountRow('الفرق', v.money, strong: true, color: tone.color),
        if (!v.isZero) AmountRow('بلا تفسير', open.isZero ? 'مفسَّر كله' : open.money),
        if (c['pendingSalesCount'] > 0) AmountRow('بيعات كانت معلّقة', '${c['pendingSalesCount']} بـ${money(c, 'pendingSalesAmount')}'),
      ]),
    );
  }
}
