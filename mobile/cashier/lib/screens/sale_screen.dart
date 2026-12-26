import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import '../src/models.dart';

class SaleScreen extends StatefulWidget {
  final CashierStore store;
  const SaleScreen({super.key, required this.store});
  @override
  State<SaleScreen> createState() => _SaleScreenState();
}

class _SaleScreenState extends State<SaleScreen> {
  static final _quantityPrefix = RegExp(r'^\s*(\d+(?:[.,]\d+)?)\s*\*\s*(.*)$');
  final _search = TextEditingController(), _received = TextEditingController();
  final _searchFocus = FocusNode();
  final _cart = <CartLine>[];
  List<Product> _results = [];
  PaymentMethod? _method;
  bool _busy = false;
  (String, BannerKind)? _message;

  CashierStore get _store => widget.store;
  Dec get _total => sumDec(_cart.map((l) => l.total));
  PaymentMethod? get _chosen =>
      _store.paymentMethods.where((m) => m.id == _method?.id).firstOrNull ??
      _store.paymentMethods.where((m) => m.isCash).firstOrNull ??
      _store.paymentMethods.firstOrNull;

  @override
  void dispose() {
    _search.dispose();
    _received.dispose();
    _searchFocus.dispose();
    super.dispose();
  }

  void _say(String text, BannerKind kind) => setState(() => _message = (text, kind));

  (Dec, String) _split(String text) {
    final m = _quantityPrefix.firstMatch(text);
    final q = m == null ? null : Dec.tryParseInput(m[1]!);
    return q != null && q.isPositive ? (q, m![2]!) : (Dec.one, text);
  }

  /// قارئ الباركود بيكتب الرقم وبيضغط Enter. "3*باركود" = تلت حبات.
  void _submitted(String text) {
    final (quantity, code) = _split(text);
    if (code.trim().isEmpty) return _searchFocus.requestFocus();
    final hit = _store.findBarcode(code);
    if (hit != null) {
      hit.$1.available ? _add(hit.$1, hit.$2, quantity) : _say('"${hit.$1.name}" مش متوفر للبيع حاليًا.', BannerKind.error);
    } else {
      setState(() => _results = _store.search(code));
      if (_results.isEmpty) _say('ما في صنف بهالاسم أو الباركود: $code', BannerKind.error);
    }
    _searchFocus.requestFocus();
  }

  Future<void> _pick(Product p) async {
    if (p.units.isEmpty) return;
    final (quantity, _) = _split(_search.text);
    final unit = p.units.length == 1
        ? p.units.first
        : await showDialog<ProductUnit>(
            context: context,
            builder: (context) => SimpleDialog(title: Text(p.name), children: [
              for (final u in p.units)
                SimpleDialogOption(
                    onPressed: () => Navigator.pop(context, u),
                    padding: const EdgeInsets.symmetric(horizontal: 24, vertical: 14),
                    child: Text('${u.name} — ${(p.price * u.factor).money} د.أ', style: const TextStyle(fontSize: 16))),
            ]),
          );
    if (unit != null && mounted) _add(p, unit, quantity);
  }

  void _add(Product p, ProductUnit u, Dec quantity) {
    if (_busy) return;
    final same = _cart.where((l) => l.unit.id == u.id).firstOrNull;
    if (same != null) {
      same.quantity += quantity;
    } else {
      final line = _store.newLine(p, u, quantity);
      if (line == null) return _say('"${p.name}" ما إله دفعة مسجّلة على الجهاز. راجع الإدارة.', BannerKind.error);
      _cart.add(line);
    }
    setState(() {
      _search.clear();
      _results = [];
      _message = null;
    });
  }

  Future<void> _editQuantity(CartLine line) async {
    final input = TextEditingController(text: '${line.quantity}');
    final value = await showDialog<Dec>(
      context: context,
      builder: (context) {
        void done() {
          final q = Dec.tryParseInput(input.text);
          // السيرفر بيخزّن الكمية بتلت خانات.
          if (q != null && q.isPositive && q == q.round(3)) Navigator.pop(context, q);
        }

        return AlertDialog(
          title: Text('كمية ${line.product.name}'),
          content: TextField(
              controller: input, autofocus: true, keyboardType: const TextInputType.numberWithOptions(decimal: true), onSubmitted: (_) => done(), decoration: InputDecoration(suffixText: line.unit.name)),
          actions: [TextButton(onPressed: () => Navigator.pop(context), child: const Text('إلغاء')), FilledButton(onPressed: done, child: const Text('تم'))],
        );
      },
    );
    if (value != null && mounted && !_busy) setState(() => line.quantity = value);
  }

  void _step(CartLine line, Dec by) => setState(() {
        final q = line.quantity + by;
        q.isPositive ? line.quantity = q : _cart.remove(line);
      });

  Future<void> _complete({String? customerId, String? customerName, Dec? paidNow}) async {
    if (_busy || _cart.isEmpty) return;
    final credit = customerId != null, total = _total;
    final method = _chosen;
    final paid = credit ? paidNow! : total;
    if (method == null && paid.isPositive) return _say('طرق الدفع لسا ما وصلت من السيرفر. اعمل مزامنة مرة وحدة.', BannerKind.error);
    setState(() => _busy = true);
    try {
      final sent = await _store.sell(lines: [..._cart], method: method, paid: paid, customerId: customerId, credit: credit);
      if (!mounted) return;
      _cart.clear();
      _received.clear();
      final what = credit ? 'تم البيع بالدين لـ$customerName' : 'تم البيع';
      _message = sent
          ? ('$what: ${total.money} د.أ', BannerKind.success)
          : ('$what: ${total.money} د.أ. محفوظة على الجهاز وبتنبعت لحالها.', BannerKind.warning);
    } catch (e) {
      debugPrint('sell: $e');
      _message = ('ما انحفظت البيعة على الجهاز، والسلة لسا موجودة. جرّب مرة تانية.', BannerKind.error);
    } finally {
      if (mounted) {
        setState(() => _busy = false);
        _searchFocus.requestFocus();
      }
    }
  }

  Future<void> _credit() async {
    final phone = TextEditingController();
    final number = await showDialog<String>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('بيع بالدين'),
        content: TextField(
            key: const Key('creditPhone'),
            controller: phone,
            autofocus: true,
            keyboardType: TextInputType.phone,
            onSubmitted: (v) => Navigator.pop(context, v),
            decoration: const InputDecoration(labelText: 'رقم الزبون المسجّل')),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context), child: const Text('إلغاء')),
          FilledButton(onPressed: () => Navigator.pop(context, phone.text), child: const Text('كمّل')),
        ],
      ),
    );
    if (number == null || number.trim().isEmpty || !mounted) return;
    final total = _total;
    final paid = _received.text.trim().isEmpty ? Dec.zero : Dec.tryParseInput(_received.text)?.round(3);
    if (paid == null || paid.isNegative) return _say('المبلغ المستلم مش رقم صحيح.', BannerKind.error);
    if (paid >= total) return _say('المبلغ المستلم بيغطي الفاتورة كلها. استعمل "إتمام البيع".', BannerKind.error);
    setState(() => _busy = true);
    dynamic customer;
    try {
      customer = await _store.api.get('/sales/credit-customer', {'phone': number.trim()});
    } catch (e) {
      if (mounted) _say('${errorText(e)} (البيع بالدين بدّه نت وزبون مسجّل.)', BannerKind.error);
      return;
    } finally {
      if (mounted) setState(() => _busy = false);
    }
    if (!mounted) return;
    final debt = Dec.json(customer['currentDebt']), added = total - paid;
    final ok = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: Text('دين على ${customer['fullName']}'),
        content: Column(mainAxisSize: MainAxisSize.min, children: [
          AmountRow('الفاتورة', total.money),
          AmountRow('مدفوع هلق', paid.money),
          AmountRow('بينضاف عالدين', added.money),
          AmountRow('دينه بعد البيعة', (debt + added).money, strong: true),
        ]),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('إلغاء')),
          FilledButton(key: const Key('confirmCredit'), onPressed: () => Navigator.pop(context, true), child: const Text('سجّل الدين')),
        ],
      ),
    );
    // السلة ممكن تكون تغيّرت؟ الحوار مانع، والمجموع نفسه اللي انعرض.
    if (ok == true && _total == total) await _complete(customerId: customer['customerId'], customerName: customer['fullName'], paidNow: paid);
  }

  @override
  Widget build(BuildContext context) => LayoutBuilder(builder: (context, box) {
        final wide = box.maxWidth >= 820;
        final items = _itemsPane();
        if (wide) {
          return Row(children: [Expanded(child: items), SizedBox(width: 380, child: SingleChildScrollView(padding: const EdgeInsets.all(16), child: _payPane(true)))]);
        }
        return Column(children: [Expanded(child: items), Padding(padding: const EdgeInsets.fromLTRB(12, 0, 12, 8), child: _payPane(false))]);
      });

  Widget _itemsPane() => Column(children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(12, 8, 12, 8),
          child: TextField(
            key: const Key('search'),
            controller: _search,
            focusNode: _searchFocus,
            autofocus: true,
            textInputAction: TextInputAction.search,
            onChanged: (t) => setState(() => _results = _split(t).$2.trim().length < 2 ? [] : _store.search(_split(t).$2)),
            // الحقل بيضل مفتوح بعد Enter: قارئ الباركود بيمسح ورا بعض بلا ما حدا يلمس الشاشة.
            onEditingComplete: () {},
            onSubmitted: _submitted,
            decoration: const InputDecoration(prefixIcon: Icon(Icons.search), hintText: 'باركود أو اسم الصنف'),
          ),
        ),
        if (_message != null) Padding(padding: const EdgeInsets.fromLTRB(12, 0, 12, 8), child: MessageBanner(_message!.$1, kind: _message!.$2)),
        if (_store.syncError != null && _store.products.isEmpty)
          Padding(padding: const EdgeInsets.fromLTRB(12, 0, 12, 8), child: MessageBanner(_store.syncError!, kind: BannerKind.warning)),
        Expanded(child: _results.isNotEmpty ? _resultsList() : _cartList()),
      ]);

  Widget _resultsList() => ListView.separated(
        itemCount: _results.length,
        separatorBuilder: (_, __) => const Divider(),
        itemBuilder: (context, i) {
          final p = _results[i];
          final promo = p.promotionAt(_store.now());
          return ListTile(
            title: Text(p.name),
            subtitle: promo == null ? null : Text('عرض: ${promo.title}', style: const TextStyle(color: AppColors.green)),
            trailing: Text(p.price.money, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w700)),
            onTap: () => _pick(p),
          );
        },
      );

  Widget _cartList() {
    if (_cart.isEmpty) {
      return EmptyState(
          icon: Icons.shopping_cart_outlined,
          title: 'السلة فاضية',
          message: _store.products.isEmpty ? 'الأصناف لسا ما نزلت على الجهاز. لازم مزامنة مرة وحدة مع نت.' : 'امسح باركود أو اكتب اسم الصنف.');
    }
    return ListView.separated(
      itemCount: _cart.length,
      separatorBuilder: (_, __) => const Divider(),
      itemBuilder: (context, i) {
        final l = _cart[i];
        return Padding(
          padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
          child: Row(children: [
            Expanded(
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(l.product.name, style: const TextStyle(fontWeight: FontWeight.w700)),
                Text('${l.unit.name} × ${l.unitPrice.money}', style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
                if (l.promotionAmount.isPositive)
                  Text('عرض ${l.promotion!.title}: وفّر ${l.promotionAmount.money}', style: const TextStyle(fontSize: 13, color: AppColors.green)),
                if (l.overStock) const Text('أكتر من الكمية المسجّلة. بتنباع وبتتراجع.', style: TextStyle(fontSize: 13, color: AppColors.amber)),
              ]),
            ),
            IconButton(tooltip: 'نقّص', onPressed: _busy ? null : () => _step(l, -Dec.one), icon: Icon(l.quantity > Dec.one ? Icons.remove : Icons.delete_outline)),
            InkWell(
              onTap: _busy ? null : () => _editQuantity(l),
              child: Container(
                  constraints: const BoxConstraints(minWidth: 40, minHeight: 44),
                  alignment: Alignment.center,
                  child: Text('${l.quantity}', style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w700))),
            ),
            IconButton(tooltip: 'زيد', onPressed: _busy ? null : () => _step(l, Dec.one), icon: const Icon(Icons.add)),
            SizedBox(
                width: 78,
                child: FittedBox(
                    fit: BoxFit.scaleDown,
                    alignment: AlignmentDirectional.centerEnd,
                    child: Text(l.total.money, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w700)))),
          ]),
        );
      },
    );
  }

  Widget _payPane(bool wide) {
    final total = _total, received = Dec.tryParseInput(_received.text), chosen = _chosen;
    final change = received == null ? null : received - total;
    final canSell = _cart.isNotEmpty && !_busy;
    return Column(crossAxisAlignment: CrossAxisAlignment.stretch, mainAxisSize: MainAxisSize.min, children: [
      Row(mainAxisAlignment: MainAxisAlignment.spaceBetween, children: [
        const Text('الإجمالي', style: TextStyle(fontSize: 16)),
        Text('${total.money} د.أ', key: const Key('total'), style: TextStyle(fontSize: wide ? 32 : 24, fontWeight: FontWeight.w700, color: AppColors.accent)),
      ]),
      const SizedBox(height: 8),
      Row(children: [
        Expanded(
          child: Wrap(spacing: 6, runSpacing: 6, children: [
            for (final m in _store.paymentMethods)
              ChoiceChip(
                  label: Text(m.title),
                  selected: m.id == chosen?.id,
                  labelStyle: TextStyle(fontFamily: 'packages/spkt_core/NotoSansArabic', color: m.id == chosen?.id ? Colors.white : AppColors.ink),
                  onSelected: (_) => setState(() => _method = m)),
          ]),
        ),
        const SizedBox(width: 8),
        SizedBox(
          width: 130,
          child: TextField(
              key: const Key('received'),
              controller: _received,
              onChanged: (_) => setState(() {}),
              keyboardType: const TextInputType.numberWithOptions(decimal: true),
              decoration: const InputDecoration(labelText: 'المستلم', isDense: true)),
        ),
      ]),
      if (change != null && _cart.isNotEmpty) AmountRow(change.isNegative ? 'ناقص' : 'الباقي للزبون', (change.isNegative ? -change : change).money, strong: true, color: change.isNegative ? AppColors.red : AppColors.green),
      const SizedBox(height: 8),
      Row(children: [
        Expanded(flex: 2, child: FilledButton(key: const Key('complete'), onPressed: canSell ? _complete : null, child: Text(_busy ? 'جارٍ الحفظ…' : 'إتمام البيع'))),
        const SizedBox(width: 8),
        Expanded(child: OutlinedButton(key: const Key('credit'), onPressed: canSell ? _credit : null, child: const Text('بالدين'))),
      ]),
    ]);
  }
}
