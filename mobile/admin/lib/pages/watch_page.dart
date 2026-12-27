import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../shop_clock.dart';

const _reasons = {
  'CashierError': 'غلطة كاشير', 'CustomerCancelled': 'الزبون لغى', 'SystemError': 'خطأ بالنظام', //
  'Defective': 'تالف', 'CustomerChangedMind': 'الزبون غيّر رأيه', 'WrongItem': 'صنف غلط', 'Expired': 'منتهي الصلاحية', 'Other': 'سبب تاني',
};

/// الحركات اللي بتستاهل عين صاحب المحل كل يوم. الخصم وفتح الدرج ما بيعملوا تنبيه لحالهم، فهون بيبينوا.
enum Watch {
  voids('إلغاء فاتورة', Icons.block, Tone.red, '/reports/sales/voided'),
  returns('إرجاع', Icons.undo, Tone.amber, '/reports/returns/recent'),
  discounts('خصم يدوي', Icons.percent, Tone.blue, '/reports/discounts/manual'),
  drawer('فتح درج بلا بيع', Icons.point_of_sale, Tone.accent, '/reports/cashiers/drawer-opens');

  final String title, path;
  final IconData icon;
  final Tone tone;
  const Watch(this.title, this.icon, this.tone, this.path);

  Future<Json> load(ApiClient api, String branchId, DateTime from, DateTime to, int pageSize) async => await api.get(path, {
        'branchId': branchId,
        'fromUtc': from.toIso8601String(),
        'toUtc': to.toIso8601String(),
        'pageNumber': 1,
        'pageSize': pageSize,
        'sortDirection': 'desc',
      });

  /// تقرير الدرج سطر لكل مستخدم، فالعدد مجموع فتحاتهم. الباقي سطر لكل حركة.
  Future<int> count(ApiClient api, String branchId, DateTime from, DateTime to) async {
    final r = await load(api, branchId, from, to, this == drawer ? 200 : 1);
    return this == drawer ? (r['items'] as List).fold<int>(0, (n, u) => n + (u['openCount'] as int)) : r['totalCount'];
  }

  /// (العنوان، الشرح، الوقت، المبلغ)
  (String, String, String, String?) row(Json x) => switch (this) {
        voids => (x['invoiceNumber'], '${x['voidedByUsername']} · ${_reasons[x['voidReason']] ?? 'سبب تاني'}', x['voidedAtUtc'], money(x, 'totalAmount')),
        returns => (x['invoiceNumber'], '${x['cashierUsername']} · ${_reasons[x['reason']] ?? 'سبب تاني'}', x['createdAtUtc'], money(x, 'totalAmount')),
        discounts => (x['invoiceNumber'], x['productId'] == null ? 'خصم على الفاتورة' : 'خصم على صنف', x['createdAtUtc'], money(x, 'discountAmount')),
        drawer => (x['username'], '${x['openCount']} مرة، منها ${x['withoutReasonCount']} بلا سبب${x['recentReasons'] == null ? '' : '\n${x['recentReasons']}'}', x['lastOpenedAtUtc'], null),
      };
}

class WatchPage extends StatelessWidget {
  final ApiClient api;
  final Watch watch;
  final String branchId;
  final DateTime from, to;
  final ShopClock clock;
  static const _limit = 100;
  const WatchPage({super.key, required this.api, required this.watch, required this.branchId, required this.from, required this.to, required this.clock});

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: Text('${watch.title} · اليوم')),
        body: SafeArea(
          child: Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 760),
              child: Loader<Json>(
                load: () => watch.load(api, branchId, from, to, _limit),
                builder: (context, d, _) {
                  final items = d['items'] as List;
                  return page([
                    if ((d['totalCount'] as int) > items.length) MessageBanner('آخر ${items.length} من ${d['totalCount']}. الباقي بلوحة الإدارة.', kind: BannerKind.warning),
                    for (final x in items) _tile(watch.row(x)),
                  ]);
                },
              ),
            ),
          ),
        ),
      );

  Widget _tile((String, String, String, String?) r) => Panel(
        padding: const EdgeInsets.all(12),
        child: Row(children: [
          IconTile(watch.icon, tone: watch.tone),
          const SizedBox(width: 12),
          Expanded(
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text(r.$1, style: const TextStyle(fontWeight: FontWeight.w700)),
              Text(r.$2, style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
              Text(clock.show(r.$3), style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
            ]),
          ),
          if (r.$4 != null) Amount(r.$4!, color: watch.tone.color),
        ]),
      );
}
