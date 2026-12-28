import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../shop_clock.dart';
import 'closings_page.dart';
import 'shelf_check_page.dart';
import 'watch_page.dart';

class TodayPage extends StatelessWidget {
  final ApiClient api;
  final String branchId;
  final ShopClock clock;
  final int critical;
  final VoidCallback onAlerts;
  const TodayPage({super.key, required this.api, required this.branchId, required this.clock, required this.critical, required this.onAlerts});

  static const _chartDays = 7;
  static const _day = Duration(days: 1);

  Future<Json> _sales(DateTime from, DateTime to, {bool compare = false}) async => await api.get('/reports/sales/summary', {
        'branchId': branchId,
        'fromUtc': from.toIso8601String(),
        'toUtc': to.toIso8601String(),
        // مبارح لحد نفس الساعة: يوم لسا ما خلص مقابل يوم كامل بيطلع دايمًا "نازل".
        if (compare) 'compareFromUtc': from.subtract(_day).toIso8601String(),
        if (compare) 'compareToUtc': clock.nowUtc.subtract(_day).toIso8601String(),
      });

  @override
  Widget build(BuildContext context) {
    final today = clock.todayStartUtc, tomorrow = today.add(_day);
    return Loader<List<dynamic>>(
      load: () => Future.wait<dynamic>([
        _sales(today, tomorrow, compare: true),
        _sales(clock.monthStartUtc, tomorrow),
        // الأحدث أول: بلا sortDirection السيرفر بيرجّع أقدم تقفيلات بالمحل.
        api.get('/cash-closings', {'branchId': branchId, 'pageNumber': 1, 'pageSize': 4, 'sortDirection': 'desc'}),
        Future.wait([for (final w in Watch.values) w.count(api, branchId, today, tomorrow)]),
        Future.wait([
          for (var back = _chartDays - 1; back > 0; back--) _sales(today.subtract(_day * back), today.subtract(_day * (back - 1)).subtract(const Duration(milliseconds: 1)))
        ]),
      ]),
      builder: (context, d, _) {
        final now = d[0]['period'] as Json, month = d[1]['period'] as Json, closings = d[2]['items'] as List, counts = d[3] as List<int>;
        final localToday = DateTime.utc(clock.localNow.year, clock.localNow.month, clock.localNow.day);
        final bars = [
          for (final (i, r) in (d[4] as List).indexed) (localToday.subtract(_day * (_chartDays - 1 - i)), Dec.json(r['period']['netRevenue'])),
          (localToday, Dec.json(now['netRevenue'])),
        ];
        return page([
          HeroCard(
            label: 'صافي مبيعات اليوم',
            value: money(now, 'netRevenue'),
            badge: _change(d[0]['netRevenueChangePercent']),
            footer: HeroFacts([('فاتورة', '${now['invoiceCount']}'), ('مرتجع', money(now, 'totalReturnedAmount')), ('خصومات', money(now, 'totalDiscounts'))]),
          ),
          if (critical > 0) _criticalCard(),
          const SectionTitle('رقابة اليوم'),
          _watchGrid(context, counts, today, tomorrow),
          Card(
            margin: EdgeInsets.zero,
            clipBehavior: Clip.antiAlias,
            child: ListTile(
              key: const Key('shelfCheck'),
              leading: const IconTile(Icons.inventory_2_outlined),
              title: const Text('فحص الرف', style: TextStyle(fontWeight: FontWeight.w700)),
              subtitle: const Text('كم لازم يكون من أي صنف هلق، وعدّه وإنت واقف', style: TextStyle(fontSize: 13)),
              trailing: IconButton.filled(
                key: const Key('shelfScan'),
                tooltip: 'امسح باركود وعدّ',
                icon: const Icon(Icons.qr_code_scanner, color: Colors.white),
                onPressed: () => Navigator.push(context, MaterialPageRoute<void>(builder: (_) => ShelfCheckPage(api: api, branchId: branchId, clock: clock, scan: true))),
              ),
              onTap: () => Navigator.push(context, MaterialPageRoute<void>(builder: (_) => ShelfCheckPage(api: api, branchId: branchId, clock: clock))),
            ),
          ),
          const SectionTitle('آخر 7 أيام'),
          Panel(child: DayBars(bars)),
          SectionTitle('شهر ${monthName(clock.localNow.month)}'),
          Panel(
            child: Column(children: [
              AmountRow('صافي المبيعات', money(month, 'netRevenue'), strong: true),
              AmountRow('المبيعات', money(month, 'totalSales')),
              AmountRow('المرتجع', money(month, 'totalReturnedAmount')),
              AmountRow('عدد الفواتير', '${month['invoiceCount']}'),
            ]),
          ),
          SectionTitle('الكاشيرية والتقفيلات',
              trailing: TextButton(
                  key: const Key('closings'),
                  onPressed: () => Navigator.push(context, MaterialPageRoute<void>(builder: (_) => ClosingsPage(api: api, branchId: branchId, clock: clock))),
                  child: const Text('التفاصيل'))),
          Panel(
            padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 6),
            child: closings.isEmpty
                ? const Padding(padding: EdgeInsets.all(12), child: Text('لسا ما في تقفيل لهالفرع.', textAlign: TextAlign.center))
                : Column(children: [for (final (i, c) in closings.indexed) ...[if (i > 0) const Divider(), _closing(c)]]),
          ),
        ]);
      },
    );
  }

  Widget? _change(Object? percent) {
    if (percent == null) return null;
    final p = Dec.json(percent).round(1);
    final text = p.isZero ? 'زي مبارح لهالساعة' : '${p.isNegative ? 'أقل' : 'أكتر'} من مبارح لهالساعة بـ${p.isNegative ? -p : p}%';
    return Pill(text, tone: p.isNegative ? Tone.red : Tone.green, icon: p.isZero ? null : (p.isNegative ? Icons.south : Icons.north));
  }

  Widget _criticalCard() => Material(
        color: AppColors.redSoft,
        borderRadius: BorderRadius.circular(16),
        child: InkWell(
          key: const Key('criticalCard'),
          borderRadius: BorderRadius.circular(16),
          onTap: onAlerts,
          child: Padding(
            padding: const EdgeInsets.all(14),
            child: Row(children: [
              const Icon(Icons.gpp_maybe_outlined, color: AppColors.red, size: 28),
              const SizedBox(width: 12),
              Expanded(child: Text('$critical تنبيه خطير لسا ما انقرأ', style: const TextStyle(color: AppColors.red, fontWeight: FontWeight.w700))),
              const Icon(Icons.arrow_forward_ios, size: 14, color: AppColors.red),
            ]),
          ),
        ),
      );

  Widget _watchGrid(BuildContext context, List<int> counts, DateTime from, DateTime to) => LayoutBuilder(builder: (context, box) {
        const gap = 10.0;
        final columns = box.maxWidth > 560 ? 4 : 2, width = (box.maxWidth - gap * (columns - 1)) / columns;
        return Wrap(spacing: gap, runSpacing: gap, children: [
          for (final (i, w) in Watch.values.indexed)
            SizedBox(
              width: width,
              child: Card(
                clipBehavior: Clip.antiAlias,
                child: InkWell(
                  key: Key('watch-${w.name}'),
                  onTap: counts[i] == 0
                      ? null
                      : () => Navigator.push(context, MaterialPageRoute<void>(builder: (_) => WatchPage(api: api, watch: w, branchId: branchId, from: from, to: to, clock: clock))),
                  child: Padding(
                    padding: const EdgeInsets.all(12),
                    child: Row(children: [
                      IconTile(w.icon, tone: counts[i] == 0 ? Tone.plain : w.tone),
                      const SizedBox(width: 10),
                      Expanded(
                        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                          Text('${counts[i]}', style: TextStyle(fontSize: 20, height: 1.3, fontWeight: FontWeight.w700, color: counts[i] == 0 ? AppColors.ink2 : AppColors.ink)),
                          Text(w.title, style: const TextStyle(fontSize: 12.5, height: 1.3, color: AppColors.ink2)),
                        ]),
                      ),
                    ]),
                  ),
                ),
              ),
            ),
        ]);
      });

  Widget _closing(Json c) {
    final v = Dec.json(c['variance']);
    final tone = v.isZero ? Tone.green : (v.isNegative ? Tone.red : Tone.amber);
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 10),
      child: Row(children: [
        Expanded(
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('${c['businessDate']}', textDirection: TextDirection.ltr, style: const TextStyle(fontWeight: FontWeight.w700)),
            Text('وردية ${c['shiftNumber']}', style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
          ]),
        ),
        if (!v.isZero) Padding(padding: const EdgeInsetsDirectional.only(end: 10), child: Amount('${v.isNegative ? '' : '+'}${v.money}', color: tone.color)),
        Pill(v.isZero ? 'مطابق' : (v.isNegative ? 'عجز' : 'زيادة'), tone: tone),
      ]),
    );
  }
}
