import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../shop_clock.dart';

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
        builder: (context, d, _) => (d[0] as List).isEmpty && (d[1] as List).isEmpty
            ? const EmptyState(icon: Icons.groups_outlined, title: 'ما في شركاء بهالفرع')
            : page([
                for (final p in d[0]) _partner(p),
                if ((d[1] as List).isNotEmpty) const SectionTitle('الكشوف الشهرية'),
                for (final s in d[1]) _statement(context, s),
              ]),
      );

  Widget _partner(Json p) {
    final speculative = p['speculativeProfitPercent'] != null;
    return Panel(
      child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Row(children: [
          Initial(p['fullName'], tone: speculative ? Tone.blue : Tone.accent),
          const SizedBox(width: 12),
          Expanded(
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text(p['fullName'], style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700)),
              const SizedBox(height: 4),
              Wrap(spacing: 6, runSpacing: 4, children: [
                Pill(p['typeTitle'], tone: speculative ? Tone.blue : Tone.accent),
                if (speculative) Pill('${Dec.json(p['speculativeProfitPercent'])}%', tone: Tone.blue, ltr: true),
                if (p['isActive'] != true) const Pill('موقوف', tone: Tone.red),
              ]),
            ]),
          ),
          const SizedBox(width: 8),
          Column(crossAxisAlignment: CrossAxisAlignment.end, children: [
            Amount(money(p, 'currentBalance'), color: signed(p['currentBalance']), size: 18),
            const Text('رصيده', style: TextStyle(fontSize: 12.5, color: AppColors.ink2)),
          ]),
        ]),
        const Divider(height: 24),
        if (!speculative) AmountRow('رأس ماله', money(p, 'capitalBalance')),
        AmountRow('أنصبته من الأرباح', money(p, 'sharesTotal')),
        AmountRow('سحوباته', money(p, 'withdrawalsTotal')),
        for (final (label, key) in const [('بضاعة بالتكلفة', 'atCostDeductedTotal'), ('أعاد استثماره', 'reinvestedTotal')])
          if (!Dec.json(p[key]).isZero) AmountRow(label, money(p, key)),
      ]),
    );
  }

  Widget _statement(BuildContext context, Json s) {
    final title = 'كشف ${s['month']} / ${s['year']}', stale = s['staleSinceUtc'] != null;
    return Card(
      clipBehavior: Clip.antiAlias,
      child: ListTile(
        leading: IconTile(stale ? Icons.update : Icons.description_outlined, tone: stale ? Tone.amber : Tone.green),
        title: Text(title, style: const TextStyle(fontWeight: FontWeight.w700)),
        subtitle: Text(stale ? 'قديم: لازم إعادة إصدار' : monthName(s['month']), style: TextStyle(color: stale ? AppColors.amber : AppColors.ink2)),
        trailing: Amount(money(s, 'netProfit'), color: signed(s['netProfit'])),
        onTap: () => Navigator.push(context, MaterialPageRoute<void>(builder: (_) => StatementPage(api: api, id: s['id'], title: title))),
      ),
    );
  }
}

class StatementPage extends StatelessWidget {
  final ApiClient api;
  final String id, title;
  const StatementPage({super.key, required this.api, required this.id, required this.title});

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: Text(title)),
        body: SafeArea(
          child: Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 760),
              child: Loader<Json>(
                load: () async => await api.get('/partners/statements/$id'),
                builder: (context, s, _) => page([
                  if (s['staleReason'] != null) MessageBanner('الكشف قديم: ${s['staleReason']}', kind: BannerKind.warning),
                  if ((s['uncostedItemsCount'] as int) > 0) MessageBanner('${s['uncostedItemsCount']} بند بلا تكلفة مؤكدة.', kind: BannerKind.warning),
                  HeroCard(
                    label: 'صافي الربح الموزّع',
                    value: money(s, 'netProfit'),
                    colors: heroFor(s['netProfit']),
                    footer: Dec.json(s['unallocatedAmount']).isZero ? null : HeroFacts([('غير موزّع', money(s, 'unallocatedAmount'))]),
                  ),
                  const SectionTitle('الأنصبة'),
                  for (final l in s['lines']) _line(l),
                ]),
              ),
            ),
          ),
        ),
      );

  Widget _line(Json l) => Panel(
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Row(children: [
            Initial(l['partnerName']),
            const SizedBox(width: 12),
            Expanded(
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(l['partnerName'], style: const TextStyle(fontWeight: FontWeight.w700)),
                Text('${l['typeTitle']} · \u2066${Dec.json(l['sharePercent'])}%\u2069', style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
              ]),
            ),
            Amount(money(l, 'shareAmount'), color: signed(l['shareAmount']), size: 18),
          ]),
          if (!Dec.json(l['capitalBalance']).isZero) ...[const SizedBox(height: 8), AmountRow('رأس ماله', money(l, 'capitalBalance'))],
          if (!Dec.json(l['lossCarriedIn']).isZero) AmountRow('خسارة من قبل', money(l, 'lossCarriedIn')),
          if (!Dec.json(l['lossCarriedOut']).isZero) AmountRow('خسارة للشهر الجاي', money(l, 'lossCarriedOut')),
        ]),
      );
}
