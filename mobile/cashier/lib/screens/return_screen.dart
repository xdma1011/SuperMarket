import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import '../src/models.dart';

/// الإرجاع بنت بس (زي كاشير ويندوز): السيرفر هو اللي بيعرف شو انرجع قبل.
class ReturnScreen extends StatefulWidget {
  final CashierStore store;
  const ReturnScreen({super.key, required this.store});
  @override
  State<ReturnScreen> createState() => _ReturnScreenState();
}

class _ReturnScreenState extends State<ReturnScreen> {
  static const _reasons = {'Defective': 'تالف', 'CustomerChangedMind': 'الزبون غيّر رأيه', 'WrongItem': 'صنف غلط', 'Expired': 'منتهي الصلاحية', 'Other': 'سبب تاني'};
  final _search = TextEditingController();
  List<dynamic>? _found;
  Map<String, dynamic>? _invoice;
  final _quantities = <String, TextEditingController>{};
  String _reason = 'CustomerChangedMind';
  String? _methodId;
  bool _busy = false;
  (String, BannerKind)? _message;

  // نفس الإرجاع بعد فشل = نفس المفتاح (ممكن السيرفر سجّله والرد ضاع).
  (String, String, String)? _attempt;

  @override
  void dispose() {
    _search.dispose();
    _clearQuantities();
    super.dispose();
  }

  void _clearQuantities() {
    for (final c in _quantities.values) {
      c.dispose();
    }
    _quantities.clear();
  }

  Future<void> _run(Future<void> Function() work) async {
    if (_busy) return;
    setState(() {
          _busy = true;
          _message = null;
        });
    try {
      await work();
    } catch (e) {
      _message = (errorText(e), BannerKind.error);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _find() => _run(() async {
        final r = await widget.store.api.get('/sales', {'pageNumber': 1, 'pageSize': 20, 'search': _search.text.trim(), 'branchId': widget.store.branchId});
        _found = r['items'];
        _invoice = null;
        if (_found!.isEmpty) _message = ('ما في فاتورة بهالرقم.', BannerKind.warning);
      });

  Future<void> _open(String id) => _run(() async {
        final invoice = await widget.store.api.get('/sales/$id');
        _clearQuantities();
        for (final i in invoice['items']) {
          _quantities[i['saleInvoiceItemId']] = TextEditingController();
        }
        _invoice = invoice;
        final methods = _refundable.map((r) => r.$1);
        _methodId = methods.firstOrNull ?? widget.store.paymentMethods.where((m) => m.isCash).firstOrNull?.id;
      });

  List<(String, Dec)> get _refundable =>
      [for (final r in _invoice?['refundableByMethod'] ?? const []) (r['paymentMethodId'] as String, Dec.json(r['amount']))];

  String _methodTitle(String id) {
    final r = (_invoice?['refundableByMethod'] as List?)?.where((r) => r['paymentMethodId'] == id).firstOrNull;
    return r != null ? PaymentMethod(id, r['paymentMethodName']).title : (widget.store.paymentMethods.where((m) => m.id == id).firstOrNull?.title ?? '');
  }

  Dec _left(Map<String, dynamic> i) => Dec.json(i['quantity']) - Dec.json(i['quantityReturned']);

  /// (السطر، الكمية، القيمة) لكل سطر انكتبله كمية، أو null لو فيه كمية غلط.
  List<(Map<String, dynamic>, Dec, Dec)>? get _chosen {
    final rows = <(Map<String, dynamic>, Dec, Dec)>[];
    for (final i in _invoice?['items'] ?? const []) {
      final text = _quantities[i['saleInvoiceItemId']]!.text.trim();
      if (text.isEmpty) continue;
      final q = Dec.tryParseInput(text);
      if (q == null || q.isNegative || q > _left(i) || q != q.round(3)) return null;
      if (q.isZero) continue;
      rows.add((i, q, returnValue(net: Dec.json(i['netLineTotal']), sold: Dec.json(i['quantity']), returnedBefore: Dec.json(i['quantityReturned']), returning: q)));
    }
    return rows;
  }

  Future<void> _submit() async {
    final rows = _chosen;
    if (rows == null || rows.isEmpty) return setState(() => _message = ('اكتب كمية صحيحة لصنف واحد على الأقل.', BannerKind.error));
    final value = sumDec(rows.map((r) => r.$3)), debt = Dec.json(_invoice!['remainingDebt']);
    final cash = value - value.min(debt);
    if (cash.isPositive && _methodId == null) return setState(() => _message = ('اختار كيف بترجّع المبلغ.', BannerKind.error));
    final refunds = splitRefund(cash, _methodId ?? '', _refundable);
    final ok = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('تأكيد الإرجاع'),
        content: Column(mainAxisSize: MainAxisSize.min, children: [
          AmountRow('قيمة المرتجع', value.money, strong: true),
          if (debt.isPositive) AmountRow('بينقص من دين الزبون', value.min(debt).money),
          for (final (id, amount) in refunds) AmountRow('بترجّعله ${_methodTitle(id)}', amount.money),
        ]),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('إلغاء')),
          FilledButton(key: const Key('confirmReturn'), onPressed: () => Navigator.pop(context, true), child: const Text('سجّل الإرجاع')),
        ],
      ),
    );
    if (ok != true || !mounted) return;
    final signature = '${_invoice!['id']}|${rows.map((r) => '${r.$1['saleInvoiceItemId']}:${r.$2}:${r.$1['quantityReturned']}').join(';')}';
    if (_attempt?.$1 != signature) _attempt = (signature, newRequestId(), newRequestId());
    await _run(() async {
      final r = await widget.store.api.post('/returns', {
        'originalSaleInvoiceId': _invoice!['id'],
        'clientRequestId': _attempt!.$2,
        'reason': _reason,
        'notes': null,
        'items': [for (final (i, q, _) in rows) {'saleInvoiceItemId': i['saleInvoiceItemId'], 'quantity': q.toJson()}],
        'refunds': [
          for (final (n, (id, amount)) in refunds.indexed)
            {'paymentMethodId': id, 'amount': amount.toJson(), 'externalReference': null, 'clientRequestId': n == 0 ? _attempt!.$3 : newRequestId()}
        ],
      });
      _attempt = null;
      _invoice = null;
      _found = null;
      _search.clear();
      _message = ('تم الإرجاع ${r['invoiceNumber']}: رجّع للزبون ${Dec.json(r['totalRefundedAmount']).money} د.أ', BannerKind.success);
    });
  }

  @override
  Widget build(BuildContext context) => Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 720),
          child: ListView(padding: const EdgeInsets.all(12), children: [
            TextField(
                key: const Key('invoiceSearch'),
                controller: _search,
                onSubmitted: (_) => _find(),
                textInputAction: TextInputAction.search,
                decoration: InputDecoration(hintText: 'رقم الفاتورة أو رقم الزبون', suffixIcon: IconButton(tooltip: 'ابحث', onPressed: _find, icon: const Icon(Icons.search)))),
            const SizedBox(height: 12),
            if (_message != null) ...[MessageBanner(_message!.$1, kind: _message!.$2), const SizedBox(height: 12)],
            if (_busy) const LinearProgressIndicator(),
            if (_invoice != null)
              Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: _details()))
            else if (_found != null)
              for (final s in _found!) _result(s)
            else if (_message == null)
              const Padding(
                  padding: EdgeInsets.only(top: 60),
                  child: EmptyState(icon: Icons.assignment_return_outlined, title: 'لاقي الفاتورة أول', message: 'اكتب رقم الفاتورة أو رقم الزبون، وبعدها اختار شو بدّه يرجّع.')),
          ]),
        ),
      );

  Widget _result(Map<String, dynamic> s) => Padding(
        padding: const EdgeInsets.only(bottom: 8),
        child: Card(
          clipBehavior: Clip.antiAlias,
          child: ListTile(
            leading: const IconTile(Icons.receipt_long_outlined),
            title: Text('${s['invoiceNumber']} — ${s['statusTitle']}', style: const TextStyle(fontWeight: FontWeight.w700)),
            subtitle: Text(parseUtc(s['createdAtUtc']).toLocal().toString().substring(0, 16)),
            trailing: Text(Dec.json(s['totalAmount']).money, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w700)),
            onTap: () => _open(s['id']),
          ),
        ),
      );

  List<Widget> _details() {
    final rows = _chosen;
    final methods = {for (final r in _refundable) r.$1, if (_methodId != null) _methodId!};
    return [
      Text('فاتورة ${_invoice!['invoiceNumber']} — ${Dec.json(_invoice!['totalAmount']).money} د.أ', style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700)),
      const SizedBox(height: 4),
      Align(
          alignment: AlignmentDirectional.centerStart,
          child: TextButton.icon(
              key: const Key('returnAll'),
              icon: const Icon(Icons.done_all, size: 20),
              label: const Text('رجّع كل الفاتورة'),
              onPressed: () => setState(() {
                    for (final i in _invoice!['items']) {
                      if (_left(i).isPositive) _quantities[i['saleInvoiceItemId']]!.text = '${_left(i)}';
                    }
                  }))),
      for (final i in _invoice!['items'])
        Padding(
          padding: const EdgeInsets.symmetric(vertical: 6),
          child: Row(children: [
            Expanded(child: Text('${i['productName']}\nانباع ${Dec.json(i['quantity'])}، بيترجّع لحد ${_left(i)}')),
            SizedBox(
              width: 110,
              child: TextField(
                  key: Key('qty-${i['productId']}'),
                  controller: _quantities[i['saleInvoiceItemId']],
                  enabled: _left(i).isPositive,
                  onChanged: (_) => setState(() {}),
                  keyboardType: const TextInputType.numberWithOptions(decimal: true),
                  decoration: const InputDecoration(labelText: 'الكمية')),
            ),
          ]),
        ),
      const SizedBox(height: 8),
      Wrap(spacing: 6, runSpacing: 6, children: [
        for (final e in _reasons.entries) _chip(e.value, _reason == e.key, () => setState(() => _reason = e.key)),
      ]),
      if (methods.length > 1) ...[
        const SizedBox(height: 12),
        const Text('كيف بترجّع المبلغ؟'),
        const SizedBox(height: 6),
        Wrap(spacing: 6, children: [for (final id in methods) _chip(_methodTitle(id), _methodId == id, () => setState(() => _methodId = id))]),
      ],
      const SizedBox(height: 12),
      if (rows == null)
        const MessageBanner('فيه كمية غلط أو أكتر من اللي بيترجّع.')
      else
        AmountRow('قيمة المرتجع', sumDec(rows.map((r) => r.$3)).money, strong: true),
      const SizedBox(height: 12),
      FilledButton(key: const Key('submitReturn'), onPressed: _busy ? null : _submit, child: const Text('إرجاع')),
      TextButton(onPressed: _busy ? null : () => setState(() => _invoice = null), child: const Text('فاتورة تانية')),
    ];
  }

  Widget _chip(String label, bool selected, VoidCallback onTap) => ChoiceChip(
      label: Text(label),
      selected: selected,
      labelStyle: TextStyle(fontFamily: 'packages/spkt_core/NotoSansArabic', color: selected ? Colors.white : AppColors.ink),
      onSelected: (_) => onTap());
}
