import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import '../src/models.dart';

class PendingScreen extends StatelessWidget {
  final CashierStore store;
  const PendingScreen({super.key, required this.store});

  Future<void> _discard(BuildContext context, PendingSale sale) async {
    final messenger = ScaffoldMessenger.of(context);
    final ok = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('حذف البيعة من الجهاز؟'),
        content: Text('بيعة بقيمة ${sale.total.money} د.أ رفضها السيرفر. الحذف نهائي، والإدارة بيوصلها بلاغ فيها.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('خليها')),
          FilledButton(onPressed: () => Navigator.pop(context, true), child: const Text('احذف وبلّغ الإدارة')),
        ],
      ),
    );
    if (ok != true) return;
    try {
      await store.discard(sale);
    } catch (e) {
      messenger.showSnackBar(SnackBar(content: Text('ما انحذفت: ${errorText(e)}')));
    }
  }

  @override
  Widget build(BuildContext context) {
    if (store.pending.isEmpty) return const EmptyState(icon: Icons.cloud_done_outlined, title: 'ما في بيعات معلّقة', message: 'كل البيعات وصلت للسيرفر.');
    return ListView(padding: const EdgeInsets.all(12), children: [
      AmountRow('${store.pending.length} بيعة لسا ما وصلت للسيرفر', sumDec(store.pending.map((s) => s.total)).money, strong: true),
      const SizedBox(height: 8),
      for (final s in store.pending)
        Padding(
          padding: const EdgeInsets.only(bottom: 8),
          child: Panel(
            child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
              AmountRow(s.soldAt.toLocal().toString().substring(0, 16), s.total.money, strong: true),
              if (s.lastError != null) Text(s.lastError!, style: TextStyle(color: s.rejected ? AppColors.red : AppColors.ink2)),
              if (s.rejected) Align(alignment: AlignmentDirectional.centerEnd, child: TextButton(onPressed: () => _discard(context, s), child: const Text('حذف'))),
            ]),
          ),
        ),
      OutlinedButton(onPressed: store.sendPending, child: const Text('ابعتهم هلق')),
    ]);
  }
}
