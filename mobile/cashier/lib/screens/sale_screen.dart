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

  /// الباقي للزبون من آخر بيعة: بيضل ظاهر لحد أول صنف بالبيعة الجاية (كان يختفي لحظة الحفظ).
  (Dec, Dec)? _lastChange;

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
      _lastChange = null;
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
      final received = Dec.tryParseInput(_received.text);
      _lastChange = !credit && received != null && received > total ? (received, received - total) : null;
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
          return Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Expanded(child: items),
            SizedBox(width: 400, child: SingleChildScrollView(padding: const EdgeInsets.fromLTRB(16, 8, 4, 16), child: Panel(padding: const EdgeInsets.all(20), child: _payPane(true)))),
          ]);
        }
        return Column(children: [
          Expanded(child: items),
          DecoratedBox(
            decoration: const BoxDecoration(
              color: AppColors.surface,
              borderRadius: BorderRadius.vertical(top: Radius.circular(24)),
              boxShadow: [BoxShadow(color: Color(0x1F2B211B), blurRadius: 18, offset: Offset(0, -4))],
            ),
            // مع الكيبورد المفتوح المكان بيضيق: لوحة الدفع بتنزلق، وحقل البحث بيضل ظاهر.
            child: ConstrainedBox(
              constraints: BoxConstraints(maxHeight: (box.maxHeight - 80).clamp(0, double.infinity).toDouble()),
              child: SingleChildScrollView(padding: const EdgeInsets.fromLTRB(16, 14, 16, 10), child: _payPane(false)),
            ),
          ),
        ]);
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
        Expanded(
          child: LayoutBuilder(
            builder: (context, box) => Column(children: [
              ConstrainedBox(
                constraints: BoxConstraints(maxHeight: box.maxHeight),
                child: SingleChildScrollView(child: Column(children: [
        if (_message != null) Padding(padding: const EdgeInsets.fromLTRB(12, 0, 12, 8), child: MessageBanner(_message!.$1, kind: _message!.$2)),
        if (_lastChange != null) Padding(padding: const EdgeInsets.fromLTRB(12, 0, 12, 8), child: _changeCard(_lastChange!)),
        if (_store.syncError != null && _store.products.isEmpty)
          Padding(padding: const EdgeInsets.fromLTRB(12, 0, 12, 8), child: MessageBanner(_store.syncError!, kind: BannerKind.warning)),
                ])),
              ),
              Expanded(child: _results.isNotEmpty ? _resultsList() : _cartList()),
            ]),
          ),
        ),
      ]);

  Widget _changeCard((Dec, Dec) c) => HeroCard(
        label: 'رجّع للزبون',
        value: c.$2.money,
        colors: HeroCard.good,
        badge: Pill('استلمت \u2066${c.$1.money}\u2069', tone: Tone.green),
      );

  static Tone _toneOf(Product p) => const [Tone.accent, Tone.green, Tone.blue, Tone.amber][p.name.hashCode.abs() % 4];

  Widget _resultsList() => ListView.separated(
        padding: const EdgeInsets.fromLTRB(12, 0, 12, 12),
        itemCount: _results.length,
        separatorBuilder: (_, __) => const SizedBox(height: 8),
        itemBuilder: (context, i) => _productTile(_results[i]),
      );

  Widget _productTile(Product p) {
    final promo = p.promotionAt(_store.now());
    return Card(
      clipBehavior: Clip.antiAlias,
      child: InkWell(
        onTap: () => _pick(p),
        child: Padding(
          padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 10),
          child: Row(children: [
            Initial(p.name, tone: _toneOf(p)),
            const SizedBox(width: 12),
            Expanded(
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(p.name, style: const TextStyle(fontWeight: FontWeight.w700)),
                if (promo != null) Padding(padding: const EdgeInsets.only(top: 4), child: Pill(promo.title, tone: Tone.green, icon: Icons.local_offer_outlined)),
              ]),
            ),
            const SizedBox(width: 8),
            Text(p.price.money, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700, color: AppColors.accent)),
            const SizedBox(width: 8),
            const Icon(Icons.add_circle, color: AppColors.accent),
          ]),
        ),
      ),
    );
  }

  Widget _cartList() {
    if (_cart.isEmpty) {
      final now = _store.now();
      final offers = _store.products.where((p) => p.available && p.promotionAt(now) != null).take(20).toList();
      final empty = EmptyState(
          icon: Icons.shopping_cart_outlined,
          title: 'السلة فاضية',
          message: _store.products.isEmpty ? 'الأصناف لسا ما نزلت على الجهاز. لازم مزامنة مرة وحدة مع نت.' : 'امسح باركود أو اكتب اسم الصنف.');
      if (offers.isEmpty) return empty;
      return ListView(padding: const EdgeInsets.fromLTRB(12, 0, 12, 12), children: [
        empty,
        const SectionTitle('أصناف عليها عرض'),
        const SizedBox(height: 8),
        for (final p in offers) Padding(padding: const EdgeInsets.only(bottom: 8), child: _productTile(p)),
      ]);
    }
    return ListView.separated(
      padding: const EdgeInsets.fromLTRB(12, 0, 12, 12),
      itemCount: _cart.length,
      separatorBuilder: (_, __) => const SizedBox(height: 8),
      itemBuilder: (context, i) => _cartLine(_cart[i]),
    );
  }

  Widget _cartLine(CartLine l) => Panel(
        padding: const EdgeInsets.fromLTRB(12, 10, 12, 10),
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Expanded(child: Text(l.product.name, style: const TextStyle(fontWeight: FontWeight.w700))),
            const SizedBox(width: 12),
            Text(l.total.money, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700)),
          ]),
          const SizedBox(height: 6),
          Row(children: [
            Expanded(child: Text('${l.unit.name} × ${l.unitPrice.money}', style: const TextStyle(fontSize: 13, color: AppColors.ink2))),
            DecoratedBox(
              decoration: BoxDecoration(color: AppColors.accentSoft, borderRadius: BorderRadius.circular(14)),
              child: Row(mainAxisSize: MainAxisSize.min, children: [
                IconButton(
                    tooltip: 'نقّص', color: AppColors.accent, onPressed: _busy ? null : () => _step(l, -Dec.one), icon: Icon(l.quantity > Dec.one ? Icons.remove : Icons.delete_outline, size: 22)),
                InkWell(
                  onTap: _busy ? null : () => _editQuantity(l),
                  child: Container(
                      constraints: const BoxConstraints(minWidth: 40, minHeight: 44),
                      alignment: Alignment.center,
                      child: Text('${l.quantity}', style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w700, color: AppColors.accent))),
                ),
                IconButton(tooltip: 'زيد', color: AppColors.accent, onPressed: _busy ? null : () => _step(l, Dec.one), icon: const Icon(Icons.add, size: 22)),
              ]),
            ),
          ]),
          if (l.promotionAmount.isPositive || l.overStock)
            Padding(
              padding: const EdgeInsets.only(top: 8),
              child: Wrap(spacing: 6, runSpacing: 6, children: [
                if (l.promotionAmount.isPositive) Pill('عرض ${l.promotion!.title}: وفّر ${l.promotionAmount.money}', tone: Tone.green, icon: Icons.local_offer_outlined),
                if (l.overStock) const Pill('أكتر من الكمية المسجّلة. بتنباع وبتتراجع.', tone: Tone.amber, icon: Icons.info_outline),
              ]),
            ),
        ]),
      );

  /// المبلغ بالزبط، وأقرب أوراق نقد أكبر منه. كبسة وحدة بدل كتابة.
  List<Dec> _quickCash(Dec total) => [
        total,
        for (final note in const ['1', '5', '10', '20', '50', '100'])
          if (Dec.parse(note) > total) Dec.parse(note),
      ].take(4).toList();

  static IconData _methodIcon(PaymentMethod m) => m.isCash ? Icons.payments_outlined : (m.title == 'فيزا' ? Icons.credit_card : Icons.phone_iphone);

  Widget _payPane(bool wide) {
    final total = _total, received = Dec.tryParseInput(_received.text), chosen = _chosen;
    final change = received == null ? null : received - total;
    final canSell = _cart.isNotEmpty && !_busy;
    return Column(crossAxisAlignment: CrossAxisAlignment.stretch, mainAxisSize: MainAxisSize.min, children: [
      Row(crossAxisAlignment: CrossAxisAlignment.center, children: [
        Expanded(
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            const Text('الإجمالي', style: TextStyle(fontSize: 15, fontWeight: FontWeight.w700)),
            Text(_cart.isEmpty ? 'ما في أصناف' : '${_cart.length} صنف', style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
          ]),
        ),
        const SizedBox(width: 12),
        Expanded(
          flex: 2,
          child: FittedBox(
              fit: BoxFit.scaleDown,
              alignment: AlignmentDirectional.centerEnd,
              child: Text('${total.money} د.أ', key: const Key('total'), style: TextStyle(fontSize: wide ? 36 : 28, height: 1.3, fontWeight: FontWeight.w700, color: AppColors.accent))),
        ),
      ]),
      SizedBox(height: wide ? 16 : 8),
      Row(children: [
        for (final (i, m) in _store.paymentMethods.indexed) ...[if (i > 0) const SizedBox(width: 8), Expanded(child: _methodButton(m, m.id == chosen?.id))],
      ]),
      if (_cart.isNotEmpty) ...[
        SizedBox(height: wide ? 16 : 8),
        Row(children: [
          SizedBox(
            width: 116,
            child: TextField(
                key: const Key('received'),
                controller: _received,
                onChanged: (_) => setState(() {}),
                keyboardType: const TextInputType.numberWithOptions(decimal: true),
                decoration: const InputDecoration(labelText: 'المستلم', isDense: true, fillColor: AppColors.background)),
          ),
          if (chosen?.isCash ?? false) ...[
            const SizedBox(width: 8),
            Expanded(
              child: SingleChildScrollView(
                scrollDirection: Axis.horizontal,
                child: Row(children: [
                  for (final (i, amount) in _quickCash(total).indexed)
                    Padding(
                      padding: const EdgeInsetsDirectional.only(end: 6),
                      child: ActionChip(
                        key: Key('quick-$i'),
                        label: Text(i == 0 ? 'بالزبط' : '$amount'),
                        labelStyle: const TextStyle(fontFamily: 'packages/spkt_core/NotoSansArabic', fontWeight: FontWeight.w700, color: AppColors.ink),
                        padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 10),
                        onPressed: () => setState(() => _received.text = '$amount'),
                      ),
                    ),
                ]),
              ),
            ),
          ],
        ]),
        if (change != null) ...[
          const SizedBox(height: 8),
          Container(
            padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 4),
            decoration: BoxDecoration(color: change.isNegative ? AppColors.redSoft : AppColors.greenSoft, borderRadius: BorderRadius.circular(12)),
            child: AmountRow(change.isNegative ? 'ناقص' : 'الباقي للزبون', (change.isNegative ? -change : change).money, strong: true, color: change.isNegative ? AppColors.red : AppColors.green),
          ),
        ],
      ],
      SizedBox(height: wide ? 20 : 10),
      Row(children: [
        Expanded(
            flex: 2,
            child: FilledButton(
                key: const Key('complete'),
                onPressed: canSell ? _complete : null,
                child: _busy
                    ? const Text('جارٍ الحفظ…')
                    : const Row(mainAxisAlignment: MainAxisAlignment.center, mainAxisSize: MainAxisSize.min, children: [
                        Icon(Icons.check_circle_outline, size: 22),
                        SizedBox(width: 8),
                        Flexible(child: Text('إتمام البيع', overflow: TextOverflow.ellipsis)),
                      ]))),
        const SizedBox(width: 8),
        Expanded(child: OutlinedButton(key: const Key('credit'), onPressed: canSell ? _credit : null, child: const Text('بالدين', maxLines: 1, overflow: TextOverflow.ellipsis))),
      ]),
    ]);
  }

  Widget _methodButton(PaymentMethod m, bool selected) => Semantics(
        selected: selected,
        child: Material(
          color: selected ? AppColors.accentSoft : AppColors.background,
          shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(14), side: BorderSide(color: selected ? AppColors.accent : AppColors.line, width: selected ? 1.6 : 1)),
          clipBehavior: Clip.antiAlias,
          child: InkWell(
            onTap: () => setState(() => _method = m),
            child: Padding(
              padding: const EdgeInsets.symmetric(vertical: 11, horizontal: 6),
              child: Row(mainAxisAlignment: MainAxisAlignment.center, children: [
                Icon(_methodIcon(m), size: 20, color: selected ? AppColors.accent : AppColors.ink2),
                const SizedBox(width: 6),
                Flexible(
                    child: Text(m.title,
                        maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontWeight: selected ? FontWeight.w700 : FontWeight.w400, color: selected ? AppColors.accent : AppColors.ink))),
              ]),
            ),
          ),
        ),
      );
}
