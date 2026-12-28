import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import '../src/models.dart';

Widget _frame(BuildContext context, {required String title, required Widget child, List<Widget> actions = const []}) => AlertDialog(
      title: Row(children: [
        Expanded(child: Text(title)),
        IconButton(tooltip: 'إغلاق', onPressed: () => Navigator.pop(context), icon: const Icon(Icons.close)),
      ]),
      contentPadding: const EdgeInsets.fromLTRB(16, 0, 16, 16),
      insetPadding: const EdgeInsets.all(16),
      content: SizedBox(width: 560, height: 520, child: child),
      actions: actions.isEmpty ? null : actions,
    );

String clockText(DateTime utc) => utc.toLocal().toString().substring(11, 16);

/// الفواتير المعلّقة: كبسة بترجّعها. بترجّع المختارة، والمستدعي هو اللي بينزّلها بالسلة.
Future<HeldCart?> pickHeld(BuildContext context, CashierStore store) => showDialog<HeldCart>(
      context: context,
      builder: (context) => ListenableBuilder(
        listenable: store,
        builder: (context, _) => _frame(
          context,
          title: 'الفواتير المعلّقة',
          child: store.held.isEmpty
              ? const EmptyState(icon: Icons.pause_circle_outline, title: 'ما في فواتير معلّقة', message: 'علّق فاتورة لما الزبون بدّه يبدّل صنف والدور واقف.')
              : ListView.separated(
                  itemCount: store.held.length,
                  separatorBuilder: (_, __) => const SizedBox(height: 8),
                  itemBuilder: (context, i) {
                    final h = store.held[i];
                    return Card(
                      clipBehavior: Clip.antiAlias,
                      child: ListTile(
                        key: Key('held-$i'),
                        autofocus: i == 0,
                        leading: IconTile(h.orderId == null ? Icons.pause : Icons.shopping_bag_outlined, tone: Tone.amber),
                        title: Row(children: [
                          Expanded(child: Text('${clockText(h.at)} · ${h.lines.length} صنف', style: const TextStyle(fontWeight: FontWeight.w700))),
                          Text(h.total.money, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700)),
                        ]),
                        subtitle: Text([if (h.label != null) '📝 ${h.label}', if (h.note != null) h.note!, if (h.customerPhone != null) h.customerPhone!, h.lines.map((l) => '${l.product.name} × ${l.quantity}').join('، ')].join(' · '),
                            maxLines: 2, overflow: TextOverflow.ellipsis),
                        trailing: Row(mainAxisSize: MainAxisSize.min, children: [
                          IconButton(key: Key('label-$i'), tooltip: 'ملاحظة', icon: const Icon(Icons.edit_note, color: AppColors.ink2), onPressed: () => askHeldLabel(context, store, h)),
                          IconButton(
                            key: Key('delete-$i'),
                            tooltip: 'احذفها',
                            icon: const Icon(Icons.delete_outline, color: AppColors.red),
                            onPressed: () async {
                              if (await askYesNo(context, title: 'حذف الفاتورة المعلّقة؟', body: '${h.lines.length} صنف بقيمة ${h.total.money} د.أ.\nبتطلع للإدارة بملخّص الوردية.', yes: 'احذف')) await store.discardHeld(h);
                            }),
                        ]),
                        onTap: () => Navigator.pop(context, h),
                      ),
                    );
                  }),
        ),
      ),
    );

/// كلمة بتميّز المعلّقة. true = انحفظت.
Future<bool> askHeldLabel(BuildContext context, CashierStore store, HeldCart cart) async {
  final text = TextEditingController(text: cart.label);
  final label = await showDialog<String>(
    context: context,
    builder: (context) => AlertDialog(
      title: const Text('ملاحظة على المعلّقة'),
      content: TextField(
          key: const Key('heldLabel'), controller: text, autofocus: true, maxLength: 80, onSubmitted: (t) => Navigator.pop(context, t), decoration: const InputDecoration(labelText: 'مثلًا: أبو أحمد، بدّه علبة زيت سليمة')),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('إلغاء')),
        FilledButton(key: const Key('saveLabel'), onPressed: () => Navigator.pop(context, text.text), child: const Text('احفظ')),
      ],
    ),
  );
  if (label == null) return false;
  await store.labelHeld(cart, label);
  return true;
}

/// طلبات جهّزها مساعد الكاشير من تلفونه. بدها نت.
Future<Map<String, dynamic>?> pickPreparedOrder(BuildContext context, CashierStore store) => showDialog<Map<String, dynamic>>(
      context: context,
      builder: (context) => _frame(
        context,
        title: 'طلبات جاهزة',
        child: Loader<List<dynamic>>(
          load: () async => await store.api.get('/prepared-orders', {'branchId': store.branchId}),
          builder: (context, orders, reload) => ListView(children: [
            if (orders.isEmpty) const Padding(padding: EdgeInsets.only(top: 60), child: EmptyState(icon: Icons.shopping_bag_outlined, title: 'ما في طلبات جاهزة', message: 'أول ما المساعد يجهّز طلب بيبين هون.')),
            for (final o in orders)
              Padding(
                padding: const EdgeInsets.only(bottom: 8),
                child: Card(
                  clipBehavior: Clip.antiAlias,
                  child: ListTile(
                    key: Key('order-${o['ticketNumber']}'),
                    leading: CircleAvatar(backgroundColor: AppColors.accent, child: Text('${o['ticketNumber']}', style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w700))),
                    title: Row(children: [
                      Expanded(child: Text('جهّزه ${o['preparedByName']}', style: const TextStyle(fontWeight: FontWeight.w700))),
                      Text(Dec.json(o['estimatedTotal']).money, textDirection: TextDirection.ltr, style: const TextStyle(fontWeight: FontWeight.w700)),
                    ]),
                    subtitle: Text([clockText(parseUtc(o['createdAtUtc'])), if ((o['note'] ?? '').toString().trim().isNotEmpty) o['note'], (o['items'] as List).map((i) => '${i['productName']} × ${Dec.json(i['quantity'])}').join('، ')].join(' · '),
                        maxLines: 3, overflow: TextOverflow.ellipsis),
                    trailing: IconButton(
                        tooltip: 'إلغاء الطلب',
                        icon: const Icon(Icons.close, color: AppColors.red),
                        onPressed: () async {
                          if (!await askYesNo(context, title: 'إلغاء طلب ${o['ticketNumber']}؟', body: 'الزبون راح أو انضرب بالغلط.', yes: 'ألغِ الطلب', no: 'خليه')) return;
                          try {
                            await store.api.post('/prepared-orders/${o['id']}/cancel', null);
                          } catch (e) {
                            if (context.mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text('ما انلغى الطلب: ${errorText(e)}')));
                          }
                          await reload();
                        }),
                    onTap: () => Navigator.pop(context, o as Map<String, dynamic>),
                  ),
                ),
              ),
          ]),
        ),
      ),
    );

/// معرفة السعر بس: ما بيضيف إشي للسلة، وبيفحص صنف ورا صنف.
Future<void> checkPrice(BuildContext context, CashierStore store) => showDialog<void>(context: context, builder: (context) => _PriceCheck(store));

class _PriceCheck extends StatefulWidget {
  final CashierStore store;
  const _PriceCheck(this.store);
  @override
  State<_PriceCheck> createState() => _PriceCheckState();
}

class _PriceCheckState extends State<_PriceCheck> {
  final _text = TextEditingController(), _focus = FocusNode();
  List<Product> _found = [];
  (Product, ProductUnit)? _shown;

  @override
  void dispose() {
    _text.dispose();
    _focus.dispose();
    super.dispose();
  }

  void _submit(String t) {
    final hit = widget.store.findBarcode(t);
    setState(() {
      _found = hit == null ? widget.store.search(t) : [];
      _shown = hit ?? (_found.length == 1 && _found.first.units.isNotEmpty ? (_found.first, _found.first.units.first) : null);
      if (_shown != null) _text.clear();
    });
    _focus.requestFocus();
  }

  @override
  Widget build(BuildContext context) => _frame(
        context,
        title: 'معرفة السعر',
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          TextField(
              key: const Key('priceSearch'),
              controller: _text,
              focusNode: _focus,
              autofocus: true,
              onChanged: (t) => setState(() => _found = t.trim().length < 2 ? [] : widget.store.search(t)),
              onEditingComplete: () {},
              onSubmitted: _submit,
              decoration: const InputDecoration(prefixIcon: Icon(Icons.search), hintText: 'باركود، اسم، أو تصنيف')),
          const SizedBox(height: 12),
          Expanded(
            child: ListView(children: [
              if (_shown case (final p, final u)) ...[
                HeroCard(
                  label: '${p.name} · ${u.name}',
                  value: (p.price * u.factor).money,
                  colors: HeroCard.good,
                  footer: p.units.length < 2 ? null : HeroFacts([for (final x in p.units.take(3)) (x.name, (p.price * x.factor).money)]),
                ),
                if (p.promotionAt(widget.store.now()) case final promo?)
                  Padding(padding: const EdgeInsets.only(top: 8), child: MessageBanner('عرض: ${promo.title} (${promo.bundleQuantity} بـ${promo.bundlePrice.money})', kind: BannerKind.success)),
                const SizedBox(height: 12),
              ],
              for (final p in _found)
                ListTile(
                    title: Text(p.name),
                    trailing: Text(p.price.money, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700, color: AppColors.accent)),
                    onTap: p.units.isEmpty ? null : () => setState(() => _shown = (p, p.units.first))),
            ]),
          ),
        ]),
      );
}

/// سبب فتح الدرج اختياري. null = ألغى، وما بينسجّل إشي.
Future<({String? reason})?> askDrawerReason(BuildContext context) {
  final text = TextEditingController();
  return showDialog<({String? reason})>(
    context: context,
    builder: (context) {
      void done([String? quick]) => Navigator.pop(context, (reason: quick ?? (text.text.trim().isEmpty ? null : text.text.trim())));
      return AlertDialog(
        title: const Text('فتح الصندوق'),
        content: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          const Text('الفتحة بتنسجّل باسمك ووقتها.', style: TextStyle(color: AppColors.ink2)),
          const SizedBox(height: 12),
          Wrap(spacing: 8, runSpacing: 8, children: [
            for (final r in const ['صرف فكة', 'دفع لمورد', 'عدّ الصندوق', 'غلط بالباقي']) ActionChip(label: Text(r), onPressed: () => done(r)),
          ]),
          const SizedBox(height: 12),
          TextField(key: const Key('drawerReason'), controller: text, autofocus: true, onSubmitted: (_) => done(), decoration: const InputDecoration(labelText: 'سبب تاني (اختياري)')),
        ]),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context), child: const Text('إلغاء')),
          FilledButton(key: const Key('openDrawer'), onPressed: done, child: const Text('سجّل الفتح')),
        ],
      );
    },
  );
}

/// رقم الزبون للفاتورة (اختياري). '' = شيله، null = ألغى.
Future<String?> askPhone(BuildContext context, {required String title, String initial = '', Key? fieldKey, String ok = 'تم'}) {
  final text = TextEditingController(text: initial);
  String? error;
  return showDialog<String>(
    context: context,
    builder: (context) => StatefulBuilder(builder: (context, refresh) {
      void done() {
        final t = text.text.replaceAllMapped(RegExp('[٠-٩]'), (m) => '${m[0]!.codeUnitAt(0) - 0x660}').trim();
        final digits = t.replaceAll(RegExp(r'[^0-9]'), '').length;
        if (t.isEmpty || (digits >= 7 && digits <= 15 && RegExp(r'^[0-9 +-]+$').hasMatch(t))) return Navigator.pop(context, t);
        refresh(() => error = 'الرقم مش مزبوط. مثال: 0791234567');
      }

      return AlertDialog(
        title: Text(title),
        content: TextField(
            key: fieldKey, controller: text, autofocus: true, keyboardType: TextInputType.phone, onSubmitted: (_) => done(), decoration: InputDecoration(labelText: 'رقم الزبون', errorText: error)),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context), child: const Text('إلغاء')),
          FilledButton(onPressed: done, child: Text(ok)),
        ],
      );
    }),
  );
}
