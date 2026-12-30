import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import '../src/models.dart';
import '../src/receipt.dart';
import 'sale_dialogs.dart';

class SaleScreen extends StatefulWidget {
  final CashierStore store;

  /// الشاشة ظاهرة: الاختصارات وقارئ الباركود بيشتغلوا وهي قدّام الكاشير بس.
  final bool active;
  const SaleScreen({super.key, required this.store, this.active = true});
  @override
  State<SaleScreen> createState() => _SaleScreenState();
}

class _SaleScreenState extends State<SaleScreen> {
  static final _quantityPrefix = RegExp(r'^\s*(\d+(?:[.,]\d+)?)\s*\*\s*(.*)$');
  final _search = TextEditingController(), _received = TextEditingController();
  final _searchFocus = FocusNode(), _receivedFocus = FocusNode();
  final _scroll = ScrollController();
  final _cart = <CartLine>[];
  List<Product> _results = [];
  bool _more = false;
  final _highlighted = GlobalKey();
  PaymentMethod? _method;
  bool _busy = false, _wide = false;

  /// السطر المختار بنتائج البحث (أسهم الكيبورد)، وآخر صنف انضاف (بيتلوّن).
  int _highlight = -1;
  CartLine? _fresh;
  String _phone = '';
  String? _orderId, _orderNote;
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
  void initState() {
    super.initState();
    FocusManager.instance.addEarlyKeyEventHandler(_onKey);
  }

  /// رقم السلة: نفسه بالحفظ والتعليق والاسترجاع، وبيصير رقم البيعة.
  String _cartId = newRequestId(), _savedCart = '';

  /// السلة كانت معلّقة: شو كان فيها، واسمها.
  HeldSnapshot? _held;
  String? _label;

  /// آخر وحدة انعلّقت، لزر "اكتب ملاحظة" تحت الرسالة.
  HeldCart? _justHeld;

  /// كل تغيير بالشاشة بيمر من هون، فما في طريقة سطر ينضاف وينتسى حفظه.
  @override
  void setState(VoidCallback fn) {
    super.setState(fn);
    _persist();
  }

  void _persist() {
    if (_cart.isEmpty && _held != null) _dropHeld();
    final now = _cart.isEmpty ? '' : '$_cartId|$_phone|$_orderId|${_cart.map((l) => '${l.unit.id}:${l.quantity}').join(',')}';
    if (now == _savedCart) return;
    _savedCart = now;
    _store.saveCart(_cart.isEmpty ? null : _asHeld());
  }

  /// معلّقة رجعت للسلة وتفرّغت بلا بيع = زي ما انحذفت من القائمة. رقم جديد: الزبون الجاي ما إله علاقة ببلاغها.
  void _dropHeld() {
    final was = _held!, id = _cartId, label = _label;
    _held = _label = null;
    _cartId = newRequestId();
    _store.reportHeld(id, was, 'Discarded', label: label).catchError((Object e) => debugPrint('held: $e'));
  }

  void _load(HeldCart cart) {
    _held = cart.held;
    _label = cart.label;
    _cart.addAll(cart.lines);
    _phone = cart.customerPhone ?? '';
    _orderId = cart.orderId;
    _orderNote = cart.note;
    _lastChange = null;
  }

  @override
  void didUpdateWidget(SaleScreen old) {
    super.didUpdateWidget(old);
    final cart = _store.takeRestoredCart();
    if (cart == null) return;
    _cart.isEmpty ? _load(cart) : _store.hold(cart);
    _message = ('رجعت السلة اللي كانت مفتوحة (${cart.at.toLocal().toString().substring(0, 16)}). تأكد إنها لنفس الزبون.', BannerKind.warning);
    _persist();
  }

  @override
  void dispose() {
    FocusManager.instance.removeEarlyKeyEventHandler(_onKey);
    // الجلسة انتهت أو خرج والسلة معبّاية: بتنحفظ بالمعلّقة بدل ما تضيع. (وقت الحفظ السلة إما انباعت وفضيت، أو لسا ما انحفظت.)
    if (_cart.isNotEmpty) _store.hold(_asHeld());
    _scroll.dispose();
    _search.dispose();
    _received.dispose();
    _searchFocus.dispose();
    _receivedFocus.dispose();
    super.dispose();
  }

  HeldCart _asHeld() =>
      HeldCart(id: _cartId, at: _store.now(), lines: [..._cart], customerPhone: _phone.isEmpty ? null : _phone, orderId: _orderId, note: _orderNote, label: _label, held: _held);

  void _emptyCart() {
    _held = _label = null;
    _cart.clear();
    _cartId = newRequestId();
    _received.clear();
    _phone = '';
    _orderId = _orderNote = null;
    _fresh = null;
  }

  /// على الكمبيوتر التركيز بيرجع لخانة الباركود بعد كل كبسة. على التلفون لأ: الكيبورد بيطلع وبيغطي الشاشة.
  void _back() {
    if (_wide && mounted) _searchFocus.requestFocus();
  }

  // ===== الكيبورد وقارئ الباركود =====
  DateTime _lastTyped = DateTime(2000);

  KeyEventResult _onKey(KeyEvent e) {
    if (e is KeyUpEvent || !widget.active || !mounted || ModalRoute.of(context)?.isCurrent == false) return KeyEventResult.ignored;
    final key = e.logicalKey, typing = _search.text.isNotEmpty, inReceived = _receivedFocus.hasFocus;
    final action = switch (key) {
      LogicalKeyboardKey.f2 => () => _searchFocus.requestFocus(),
      LogicalKeyboardKey.f4 => _price,
      LogicalKeyboardKey.f6 => () => _receivedFocus.requestFocus(),
      LogicalKeyboardKey.f8 => _hold,
      LogicalKeyboardKey.f9 => _resume,
      LogicalKeyboardKey.f12 => () => _complete(),
      LogicalKeyboardKey.escape => _escape,
      LogicalKeyboardKey.delete when !typing && !inReceived && _cart.isNotEmpty => () => _remove(_cart.last),
      LogicalKeyboardKey.numpadAdd when !typing && !inReceived && _cart.isNotEmpty => () => _step(_cart.last, Dec.one),
      LogicalKeyboardKey.numpadSubtract when !typing && !inReceived && _cart.isNotEmpty && _cart.last.quantity > Dec.one => () => _step(_cart.last, -Dec.one),
      LogicalKeyboardKey.arrowDown when _results.isNotEmpty => () => _move((_highlight + 1) % _results.length),
      LogicalKeyboardKey.arrowUp when _results.isNotEmpty => () => _move((_highlight <= 0 ? _results.length : _highlight) - 1),
      // بعض القارئات بتنهي المسح بـTab.
      LogicalKeyboardKey.tab when typing && _searchFocus.hasFocus => () => _submitted(_search.text),
      _ => null,
    };
    if (action != null) {
      if (!_busy && (e is KeyDownEvent || key == LogicalKeyboardKey.arrowDown || key == LogicalKeyboardKey.arrowUp)) action();
      return KeyEventResult.handled;
    }

    // مسح والتركيز على زر أو ولا إشي: أول الأرقام كانت بتضيع، وEnter بتكبس الزر. بنجمّعهم إحنا لحد Enter.
    final now = DateTime.now(), chained = now.difference(_lastTyped) < const Duration(milliseconds: 100);
    if (inReceived || (_searchFocus.hasFocus && !chained) || _busy) return KeyEventResult.ignored;
    if (chained && (key == LogicalKeyboardKey.enter || key == LogicalKeyboardKey.numpadEnter)) {
      _lastTyped = DateTime(2000);
      _submitted(_search.text);
      return KeyEventResult.handled;
    }
    final c = e.character;
    if (c == null || c.trim().isEmpty || c.codeUnitAt(0) < 32 || HardwareKeyboard.instance.isControlPressed || HardwareKeyboard.instance.isAltPressed) return KeyEventResult.ignored;
    _lastTyped = now;
    // أول حرف بس بيستبدل المحدَّد: الخانة على الكمبيوتر بتحدّد كل نصها لحظة التركيز، فتاني رقم كان يمحي الأول.
    final replaced = !chained && _search.selection.isValid && !_search.selection.isCollapsed;
    _search.text = replaced ? c : _search.text + c;
    _typed(_search.text);
    _searchFocus.requestFocus();
    void end() => _search.selection = TextSelection.collapsed(offset: _search.text.length);
    end();
    WidgetsBinding.instance.addPostFrameCallback((_) => mounted ? end() : null);
    return KeyEventResult.handled;
  }

  void _typed(String t) => setState(() => _look(_split(t).$2));

  void _look(String text) {
    final found = text.trim().length < 2 ? (items: <Product>[], more: false) : _store.find(text);
    _results = found.items;
    _more = found.more;
    _highlight = -1;
  }

  /// السطر المختار لازم يضل ظاهر: كان ينزل تحت الشاشة والكاشير يضيف صنف ما بيشوفه.
  void _move(int to) {
    setState(() => _highlight = to);
    WidgetsBinding.instance.addPostFrameCallback((_) {
      final row = _highlighted.currentContext;
      if (row != null && row.mounted) Scrollable.ensureVisible(row, alignment: .5);
    });
  }

  Future<void> _escape() async {
    if (_search.text.isNotEmpty || _results.isNotEmpty) {
      return setState(() {
        _search.clear();
        _results = [];
      });
    }
    if (_cart.isEmpty) return;
    if (await askYesNo(context, title: 'تفريغ السلة؟', body: 'الأصناف بتنشال وما بينسجّل إشي.', yes: 'فرّغها') && mounted) {
      setState(() {
        if (_held != null) _dropHeld();
        _emptyCart();
      });
    }
    _back();
  }

  // ===== تعليق، طلبات جاهزة، درج =====
  Future<void> _hold() async {
    if (_busy) return;
    if (_cart.isEmpty) return _say('السلة فاضية، ما في إشي يتعلّق.', BannerKind.warning);
    final cart = _asHeld();
    setState(() => _busy = true);
    try {
      await _store.hold(cart);
      if (!mounted) return;
      _emptyCart();
      _justHeld = cart;
      _lastChange = null;
      _message = ('انعلّقت الفاتورة (${cart.total.money} د.أ). بترجع من "المعلّقة".', BannerKind.success);
    } catch (e) {
      debugPrint('hold: $e');
      _message = ('ما انعلّقت الفاتورة، والسلة لسا موجودة.', BannerKind.error);
    } finally {
      if (mounted) setState(() => _busy = false);
      _back();
    }
  }

  Future<void> _labelJustHeld() async {
    final cart = _store.held.where((h) => h.id == _justHeld?.id).firstOrNull;
    if (cart != null && await askHeldLabel(context, _store, cart) && mounted) setState(() => _justHeld = null);
    _back();
  }

  /// قبل ما تنزل سلة تانية: المفتوحة بتتعلّق لحالها، فما في طريقة تضيع بالغلط.
  Future<bool> _makeRoom() async {
    if (_cart.isEmpty) return true;
    await _hold();
    return _cart.isEmpty;
  }

  Future<void> _resume() async {
    final cart = await pickHeld(context, _store);
    if (cart == null || !mounted || !await _makeRoom()) return _back();
    setState(() {
      _cartId = cart.id;
      _load(cart);
      _message = ('رجعت الفاتورة المعلّقة.', BannerKind.success);
    });
    // بتنكتب كسلة مفتوحة أول، وبعدها بتنشال من المعلّقة: ولا لحظة بتكون مش محفوظة.
    await _store.saveCart(_asHeld());
    await _store.release(cart);
    _back();
  }

  Future<void> _preparedOrder() async {
    final order = await pickPreparedOrder(context, _store);
    if (order == null || !mounted || !await _makeRoom() || !mounted) return _back();
    // بسعر الجهاز الحالي ونسخته (زي أي ضربة باركود)، مش بسعر لحظة التجهيز.
    final missing = <String>[];
    for (final i in order['items']) {
      final p = _store.products.where((p) => p.id == i['productId'] && p.available).firstOrNull;
      final u = p?.units.where((u) => u.id == i['productUnitId']).firstOrNull;
      final line = u == null ? null : _store.newLine(p!, u, Dec.json(i['quantity']));
      line == null ? missing.add(i['productName']) : _cart.add(line);
    }
    setState(() {
      _lastChange = null;
      if (_cart.isNotEmpty) {
        _orderId = order['id'];
        _orderNote = 'طلب ${order['ticketNumber']}';
      }
      _message = missing.isEmpty
          ? ('نزل طلب ${order['ticketNumber']} (جهّزه ${order['preparedByName']}).', BannerKind.success)
          : ('أصناف من الطلب مش موجودة على الجهاز، اضربها يدوي: ${missing.join('، ')}', BannerKind.error);
    });
    _back();
  }

  Future<void> _openDrawer() async {
    final answer = await askDrawerReason(context);
    if (answer == null || !mounted) return _back();
    try {
      final opened = _store.printer.openDrawer();
      await _store.recordDrawerOpen(answer.reason);
      final failure = await opened;
      if (!mounted) return;
      final waiting = _store.waitingDrawerOpens;
      _say(failure ?? (waiting == 0 ? 'انسجّل فتح الصندوق.' : 'انحفظ فتح الصندوق على الجهاز، وبينبعت لما يرجع النت.'), failure == null && waiting == 0 ? BannerKind.success : BannerKind.warning);
    } catch (e) {
      debugPrint('drawer: $e');
      if (mounted) _say('ما انحفظ فتح الصندوق على الجهاز. جرّب مرة تانية.', BannerKind.error);
    }
    _back();
  }

  Future<void> _price() async {
    await checkPrice(context, _store);
    _back();
  }

  Future<void> _askCustomer() async {
    final phone = await askPhone(context, title: 'رقم الزبون (اختياري)', initial: _phone, fieldKey: const Key('customerPhone'));
    if (phone != null && mounted) setState(() => _phone = phone);
    _back();
  }

  Future<void> _reprint() async {
    final failure = await _store.printer.print(_store.printer.last!);
    if (mounted) _say(failure ?? 'انطبعت آخر فاتورة.', failure == null ? BannerKind.success : BannerKind.warning);
    _back();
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
    if (_highlight >= 0 && _highlight < _results.length) {
      _pick(_results[_highlight]);
      return;
    }
    if (code.trim().isEmpty) return _searchFocus.requestFocus();
    final hit = _store.findBarcode(code);
    if (hit != null) {
      hit.$1.available ? _add(hit.$1, hit.$2, quantity) : _notFound('"${hit.$1.name}" مش متوفر للبيع حاليًا.');
    } else {
      setState(() => _look(code));
      // نتيجة وحدة = Enter بيضيفها. أرقام بس لأ: باركود مقروء ناقص كان بيبيع صنف غلط.
      if (_results.length == 1 && !RegExp(r'^[\d٠-٩\s]+$').hasMatch(code)) {
        _pick(_results.single);
        return;
      }
      if (_results.isEmpty) _notFound('ما في صنف بهالاسم أو الباركود: $code');
    }
    _searchFocus.requestFocus();
  }

  /// النص بيضل ظاهر بس محدَّد: المسحة الجاية بتستبدله. كانت تلزق فيه، فباركود واحد مش معروف كان يضيّع كل اللي بعده.
  void _notFound(String text) {
    SystemSound.play(SystemSoundType.alert);
    _say(text, BannerKind.error);
    _selectAll();
    // على الكمبيوتر رجوع التركيز بيشيل التحديد، فبنعيده بعد الإطار.
    WidgetsBinding.instance.addPostFrameCallback((_) => mounted ? _selectAll() : null);
  }

  void _selectAll() => _search.selection = TextSelection(baseOffset: 0, extentOffset: _search.text.length);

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
    _back();
  }

  void _add(Product p, ProductUnit u, Dec quantity) {
    if (_busy) return;
    final same = _cart.where((l) => l.unit.id == u.id).firstOrNull;
    if (same != null) {
      same.quantity += quantity;
      _fresh = same;
    } else {
      final line = _store.newLine(p, u, quantity);
      if (line == null) return _say('"${p.name}" ما إله دفعة مسجّلة على الجهاز. راجع الإدارة.', BannerKind.error);
      _cart.add(line);
      _fresh = line;
    }
    setState(() {
      _search.clear();
      _results = [];
      _highlight = -1;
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

  void _step(CartLine line, Dec by) {
    final q = line.quantity + by;
    if (!q.isPositive) return _remove(line);
    setState(() => line.quantity = q);
    _back();
  }

  void _remove(CartLine line) {
    setState(() {
      _cart.remove(line);
      // السلة فضيت: الطلب الجاهز ما عاد إله علاقة بالبيعة الجاية.
      if (_cart.isEmpty) _orderId = _orderNote = null;
    });
    _back();
  }

  Future<void> _complete({String? customerId, String? customerName, Dec? paidNow}) async {
    if (_busy || _cart.isEmpty) return;
    final credit = customerId != null, total = _total;
    final method = _chosen;
    final paid = credit ? paidNow! : total;
    if (method == null && paid.isPositive) return _say('طرق الدفع لسا ما وصلت من السيرفر. اعمل مزامنة مرة وحدة.', BannerKind.error);
    setState(() => _busy = true);
    final lines = [..._cart], received = Dec.tryParseInput(_received.text), phone = _phone, cartId = _cartId;
    final cash = method?.isCash ?? false;
    final what = credit ? 'تم البيع بالدين لـ$customerName' : 'تم البيع';
    var saved = false;
    try {
      final (:sent, :number) = await _store.sell(
        lines: lines,
        method: method,
        paid: paid,
        customerId: customerId,
        customerPhone: phone.isEmpty ? null : phone,
        preparedOrderId: _orderId,
        credit: credit,
        cartId: cartId,
        onSaved: () {
          final was = _held;
          if (was != null && total < was.total) _store.reportHeld(cartId, was, 'SoldForLess', label: _label, soldTotal: total).catchError((Object e) => debugPrint('held: $e'));
          // محفوظة = الزبون الجاي بيبلّش هلق. سيرفر بطيء بيكمّل بالخلفية بدل ما يوقّف الدور ويضيّع مسحات.
          saved = true;
          if (!mounted) return _cart.clear();
          setState(() {
            _emptyCart();
            _busy = false;
            _lastChange = cash && !credit && received != null && received > total ? (received, received - total) : null;
            _message = ('$what: ${total.money} د.أ', BannerKind.success);
          });
          _searchFocus.requestFocus();
        },
      );
      _printReceipt(
        Receipt(
          number: number,
          cashier: _store.api.session?.fullName ?? '',
          payment: credit ? 'بالدين (مدفوع ${paid.money})' : method!.title,
          at: _store.now(),
          cart: lines,
          shop: _store.shopName,
          customer: customerName ?? (phone.isEmpty ? null : phone),
          received: !credit && cash ? received : null,
          debt: credit ? total - paid : null,
        ),
        openDrawer: cash && paid.isPositive,
      );
      if (mounted && !sent) _say('$what: ${total.money} د.أ. محفوظة على الجهاز وبتنبعت لحالها.', BannerKind.warning);
    } catch (e) {
      debugPrint('sell: $e');
      // بعد الحفظ ما بنقول أبدًا "ما انحفظت": الكاشير بيبيعها مرة تانية.
      _message = saved
          ? ('البيعة محفوظة على الجهاز وبتنبعت لحالها.', BannerKind.warning)
          : ('ما انحفظت البيعة على الجهاز، والسلة لسا موجودة. جرّب مرة تانية.', BannerKind.error);
    } finally {
      // بعد الحفظ ممكن تكون البيعة اللي بعدها شغّالة: ما بنلمس حالتها.
      if (mounted) setState(() => saved ? null : _busy = false);
    }
  }

  /// بلا انتظار: الزبون التالي ما بيستنى الطابعة، وفشلها ما بيعني فشل البيعة.
  Future<void> _printReceipt(Receipt receipt, {required bool openDrawer}) async {
    final failure = await _store.printer.print(receipt, openDrawer: openDrawer);
    if (failure != null && mounted) _say('البيعة تمّت، بس الفاتورة ما انطبعت: $failure', BannerKind.warning);
  }

  Future<void> _credit() async {
    if (_busy || _cart.isEmpty) return;
    final number = await askPhone(context, title: 'بيع بالدين', initial: _phone, fieldKey: const Key('creditPhone'), ok: 'كمّل');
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
        final wide = _wide = box.maxWidth >= 820;
        final items = _itemsPane(wide);
        if (wide) {
          return Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            Expanded(child: items),
            SizedBox(width: box.maxWidth >= 1100 ? 420 : 360, child: SingleChildScrollView(padding: const EdgeInsets.fromLTRB(16, 16, 4, 16), child: _payPane(true))),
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
              constraints: BoxConstraints(maxHeight: (box.maxHeight - 96 - 46 * MediaQuery.textScalerOf(context).scale(1)).clamp(0, double.infinity).toDouble()),
              child: SingleChildScrollView(padding: const EdgeInsets.fromLTRB(16, 14, 16, 10), child: _payPane(false)),
            ),
          ),
        ]);
      });

  /// (الاسم، الأيقونة، الاختصار، الفعل، المفتاح)
  List<(String, IconData, String?, VoidCallback, String)> get _tools => [
        ('علّق', Icons.pause_circle_outline, 'F8', _hold, 'hold'),
        (_store.held.isEmpty ? 'المعلّقة' : 'المعلّقة (${_store.held.length})', Icons.playlist_play, 'F9', _resume, 'held'),
        ('السعر', Icons.sell_outlined, 'F4', _price, 'price'),
        (_phone.isEmpty ? 'رقم الزبون' : _phone, Icons.person_outline, null, _askCustomer, 'customer'),
        ('طلبات جاهزة', Icons.shopping_bag_outlined, null, _preparedOrder, 'orders'),
        ('فتح الصندوق', Icons.point_of_sale, null, _openDrawer, 'drawer'),
        if (_store.printer.last != null && _store.printer.settings.ready) ('اطبع آخر فاتورة', Icons.print_outlined, null, _reprint, 'reprint'),
      ];

  bool _toolOn(String key) => (key == 'held' && _store.held.isNotEmpty) || (key == 'customer' && _phone.isNotEmpty);

  Widget _toolChip((String, IconData, String?, VoidCallback, String) t) {
    final on = _toolOn(t.$5);
    return Material(
      color: on ? AppColors.accentSoft : AppColors.surface,
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12), side: BorderSide(color: on ? AppColors.accent : AppColors.line)),
      clipBehavior: Clip.antiAlias,
      child: InkWell(
        key: Key('tool-${t.$5}'),
        onTap: _busy ? null : t.$4,
        child: Padding(
          padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 9),
          child: Row(mainAxisSize: MainAxisSize.min, children: [
            Icon(t.$2, size: 19, color: on ? AppColors.accent : AppColors.ink2),
            const SizedBox(width: 7),
            Text(t.$1, style: TextStyle(fontSize: 14, fontWeight: on ? FontWeight.w700 : FontWeight.w400, color: on ? AppColors.accent : AppColors.ink)),
            if (_wide && t.$3 != null) ...[const SizedBox(width: 8), KeyHint(t.$3!)],
          ]),
        ),
      ),
    );
  }

  Widget _itemsPane(bool wide) {
    final side = wide ? 20.0 : 12.0;
    final banner = EdgeInsets.fromLTRB(side, 0, side, 8);
    return Column(children: [
      Padding(
        padding: EdgeInsets.fromLTRB(side, wide ? 16 : 8, side, 8),
        child: TextField(
          key: const Key('search'),
          controller: _search,
          focusNode: _searchFocus,
          autofocus: true,
          textInputAction: TextInputAction.search,
          onChanged: _typed,
          // الحقل بيضل مفتوح بعد Enter: قارئ الباركود بيمسح ورا بعض بلا ما حدا يلمس الشاشة.
          onEditingComplete: () {},
          onSubmitted: _submitted,
          style: wide ? const TextStyle(fontSize: 19) : null,
          decoration: InputDecoration(
            prefixIcon: const Icon(Icons.search),
            hintText: wide ? 'باركود، اسم، أو تصنيف. ‏3* قبله = تلت حبات' : 'باركود أو اسم أو تصنيف',
            suffixIcon: wide ? const Padding(padding: EdgeInsets.all(14), child: KeyHint('F2')) : null,
            contentPadding: wide ? const EdgeInsets.symmetric(vertical: 19, horizontal: 16) : null,
          ),
        ),
      ),
      Align(
        alignment: AlignmentDirectional.centerStart,
        child: SingleChildScrollView(
          scrollDirection: Axis.horizontal,
          padding: EdgeInsets.symmetric(horizontal: side),
          child: Row(children: [for (final (i, t) in _tools.indexed) Padding(padding: EdgeInsetsDirectional.only(start: i == 0 ? 0 : 8), child: _toolChip(t))]),
        ),
      ),
      const SizedBox(height: 8),
      Expanded(
        child: LayoutBuilder(
          builder: (context, box) => Column(children: [
            ConstrainedBox(
              constraints: BoxConstraints(maxHeight: box.maxHeight),
              child: SingleChildScrollView(
                child: Column(children: [
                  if (_message != null) Padding(padding: banner, child: MessageBanner(_message!.$1, kind: _message!.$2)),
                  if (_message != null && _justHeld != null && _cart.isEmpty && _message!.$1.startsWith('انعلّقت'))
                    Padding(
                        padding: banner,
                        child: Align(
                            alignment: AlignmentDirectional.centerStart,
                            child: TextButton.icon(key: const Key('labelHeld'), onPressed: _labelJustHeld, icon: const Icon(Icons.edit_note), label: const Text('اكتب ملاحظة عليها')))),
                  if (_lastChange != null && !wide) Padding(padding: banner, child: _changeCard(_lastChange!)),
                  if (_store.syncError != null && _store.products.isEmpty) Padding(padding: banner, child: MessageBanner(_store.syncError!, kind: BannerKind.warning)),
                ]),
              ),
            ),
            Expanded(child: _results.isNotEmpty ? _resultsList(side) : (box.maxWidth >= 620 && _cart.isNotEmpty ? _cartTable(side) : _cartList(side))),
          ]),
        ),
      ),
    ]);
  }

  /// جدول السلة على شاشة الكمبيوتر: كل سطر بنظرة وحدة، وآخر صنف انضاف ملوّن.
  Widget _cartTable(double side) {
    const head = TextStyle(fontSize: 13, color: AppColors.ink2);
    return Padding(
      padding: EdgeInsets.fromLTRB(side, 0, side, 16),
      child: Card(
        clipBehavior: Clip.antiAlias,
        child: Column(children: [
          Container(
            color: AppColors.surface2,
            padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 9),
            child: const Row(children: [
              Expanded(child: Text('الصنف', style: head)),
              SizedBox(width: 96, child: Text('السعر', style: head)),
              SizedBox(width: 156, child: Text('الكمية', textAlign: TextAlign.center, style: head)),
              SizedBox(width: 116, child: Text('المجموع', textAlign: TextAlign.end, style: head)),
              SizedBox(width: 44),
            ]),
          ),
          Expanded(
            child: ListView.separated(
              controller: _scroll,
              itemCount: _cart.length,
              separatorBuilder: (_, __) => const Divider(height: 1),
              // الأحدث فوق: اللي انمسح هلق دايمًا قدّام الكاشير بلا نزول.
              itemBuilder: (context, i) => _tableRow(_cart[_cart.length - 1 - i]),
            ),
          ),
        ]),
      ),
    );
  }

  Widget _tableRow(CartLine l) => AnimatedContainer(
        duration: const Duration(milliseconds: 350),
        color: identical(l, _fresh) ? AppColors.greenSoft : AppColors.surface,
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 9),
        child: Row(children: [
          Expanded(
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text(l.product.name, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700)),
              Text(l.unit.name, style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
              ..._lineNotes(l),
            ]),
          ),
          SizedBox(width: 96, child: Align(alignment: AlignmentDirectional.centerStart, child: Text(l.unitPrice.money, textDirection: TextDirection.ltr))),
          SizedBox(width: 156, child: Center(child: _stepper(l))),
          SizedBox(
              width: 116,
              child: Align(
                  alignment: AlignmentDirectional.centerEnd,
                  child: FittedBox(fit: BoxFit.scaleDown, child: Text(l.total.money, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w700))))),
          SizedBox(width: 44, child: IconButton(tooltip: 'شيله', onPressed: _busy ? null : () => _remove(l), icon: const Icon(Icons.close, size: 19, color: AppColors.ink2))),
        ]),
      );

  Widget _changeCard((Dec, Dec) c) => HeroCard(
        label: 'رجّع للزبون',
        value: c.$2.money,
        colors: HeroCard.good,
        badge: Pill('استلمت \u2066${c.$1.money}\u2069', tone: Tone.green),
      );

  static Tone _toneOf(Product p) => const [Tone.accent, Tone.green, Tone.blue, Tone.amber][p.name.hashCode.abs() % 4];

  Widget _resultsList(double side) => SingleChildScrollView(
        key: const Key('results'),
        padding: EdgeInsets.fromLTRB(side, 0, side, 12),
        child: Column(children: [
          for (final (i, p) in _results.indexed)
            Padding(key: i == _highlight ? _highlighted : null, padding: const EdgeInsets.only(bottom: 8), child: _productTile(p, selected: i == _highlight)),
          if (_more) const Padding(padding: EdgeInsets.all(8), child: Text('في نتائج أكثر. كمّل الكتابة لتضيق.', style: TextStyle(color: AppColors.ink2))),
        ]),
      );

  Widget _productTile(Product p, {bool selected = false}) {
    final promo = p.promotionAt(_store.now());
    return Card(
      color: selected ? AppColors.accentSoft : null,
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
                if (_results.isNotEmpty && p.category.isNotEmpty) Text(p.category, style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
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

  Widget _cartList(double side) {
    if (_cart.isEmpty) {
      final now = _store.now();
      final offers = _store.products.where((p) => p.available && p.promotionAt(now) != null).take(20).toList();
      final empty = EmptyState(
          icon: Icons.shopping_cart_outlined,
          title: 'السلة فاضية',
          message: _store.products.isEmpty ? 'الأصناف لسا ما نزلت على الجهاز. لازم مزامنة مرة وحدة مع نت.' : 'امسح باركود أو اكتب اسم الصنف.');
      if (offers.isEmpty) return empty;
      return ListView(padding: EdgeInsets.fromLTRB(side, 0, side, 12), children: [
        empty,
        const SectionTitle('أصناف عليها عرض'),
        const SizedBox(height: 8),
        LayoutBuilder(builder: (context, box) {
          final columns = (box.maxWidth / 330).floor().clamp(1, 4), width = (box.maxWidth - 8 * (columns - 1)) / columns;
          return Wrap(spacing: 8, runSpacing: 8, children: [for (final p in offers) SizedBox(width: width, child: _productTile(p))]);
        }),
      ]);
    }
    return ListView.separated(
      padding: EdgeInsets.fromLTRB(side, 0, side, 12),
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
            _stepper(l),
          ]),
          ..._lineNotes(l),
        ]),
      );

  Widget _stepper(CartLine l) => DecoratedBox(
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
            );

  List<Widget> _lineNotes(CartLine l) => [
          if (l.promotionAmount.isPositive || l.overStock)
            Padding(
              padding: const EdgeInsets.only(top: 8),
              child: Wrap(spacing: 6, runSpacing: 6, children: [
                if (l.promotionAmount.isPositive) Pill('عرض ${l.promotion!.title}: وفّر ${l.promotionAmount.money}', tone: Tone.green, icon: Icons.local_offer_outlined),
                if (l.overStock) const Pill('أكتر من الكمية المسجّلة. بتنباع وبتتراجع.', tone: Tone.amber, icon: Icons.info_outline),
              ]),
            ),
      ];

  /// المبلغ بالزبط، وأقرب أوراق نقد أكبر منه. كبسة وحدة بدل كتابة.
  List<Dec> _quickCash(Dec total) => [
        total,
        for (final note in const ['1', '5', '10', '20', '50', '100'])
          if (Dec.parse(note) > total) Dec.parse(note),
      ].take(4).toList();

  static IconData _methodIcon(PaymentMethod m) => m.isCash ? Icons.payments_outlined : (m.title == 'فيزا' ? Icons.credit_card : Icons.phone_iphone);

  Widget _payPane(bool wide) {
    final total = _total, received = Dec.tryParseInput(_received.text), chosen = _chosen;
    // الباقي للكاش بس: كبس «5» وبعدها غيّر لفيزا = ما في إشي بيرجع للزبون من الدرج.
    final change = received == null || !(chosen?.isCash ?? false) ? null : received - total;
    final canSell = _cart.isNotEmpty && !_busy;
    final money = FittedBox(
        fit: BoxFit.scaleDown,
        alignment: wide ? AlignmentDirectional.centerStart : AlignmentDirectional.centerEnd,
        // الرقم الجديد بيدخل بنعومة، بس دايمًا كامل: ما بينعرض مبلغ وسيط أبدًا.
        child: Text('${total.money} د.أ', key: const Key('total'), style: TextStyle(fontSize: wide ? 46 : 28, height: 1.3, fontWeight: FontWeight.w700, color: wide ? Colors.white : AppColors.accent)));
    final count = _cart.isEmpty ? 'ما في أصناف' : '${_cart.length} صنف';
    return Column(crossAxisAlignment: CrossAxisAlignment.stretch, mainAxisSize: MainAxisSize.min, children: [
      if (wide)
        _totalCard(money, count, change)
      else
        Row(children: [
          Expanded(
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              const Text('الإجمالي', style: TextStyle(fontSize: 15, fontWeight: FontWeight.w700)),
              Text(count, style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
            ]),
          ),
          const SizedBox(width: 12),
          Expanded(flex: 2, child: money),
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
                focusNode: _receivedFocus,
                onChanged: (_) => setState(() {}),
                keyboardType: const TextInputType.numberWithOptions(decimal: true),
                decoration: InputDecoration(labelText: wide ? 'المستلم F6' : 'المستلم', isDense: true, fillColor: AppColors.background)),
          ),
          if (chosen?.isCash ?? false) ...[
            const SizedBox(width: 8),
            Expanded(
              child: SingleChildScrollView(
                scrollDirection: Axis.horizontal,
                child: Row(children: [
                  if (_quickCash(total).isNotEmpty) _dollars(),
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
        if (change != null && !wide) ...[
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
                    : Row(mainAxisAlignment: MainAxisAlignment.center, mainAxisSize: MainAxisSize.min, children: [
                        const Icon(Icons.check_circle_outline, size: 22),
                        const SizedBox(width: 8),
                        const Flexible(child: Text('إتمام البيع', overflow: TextOverflow.ellipsis)),
                        if (wide) ...[const SizedBox(width: 10), const KeyHint('F12', color: Colors.white)],
                      ]))),
        const SizedBox(width: 8),
        Expanded(child: OutlinedButton(key: const Key('credit'), onPressed: canSell ? _credit : null, child: const Text('بالدين', maxLines: 1, overflow: TextOverflow.ellipsis))),
      ]),
    ]);
  }

  /// البطاقة الغامقة على الكمبيوتر: الإجمالي، والباقي للزبون (هلق، أو من آخر بيعة لحد ما تبلّش الجاية).
  Widget _totalCard(Widget money, String count, Dec? change) {
    final last = _lastChange;
    final showLast = _cart.isEmpty && last != null;
    final (label, amount, color) = showLast
        ? ('رجّع للزبون', last.$2, const Color(0xFF8BE0A8))
        : change == null
            ? ('', Dec.zero, Colors.white)
            : change.isNegative
                ? ('ناقص', -change, const Color(0xFFFFB4A9))
                : ('الباقي للزبون', change, const Color(0xFF8BE0A8));
    return Container(
      padding: const EdgeInsets.all(22),
      decoration: BoxDecoration(
        gradient: const LinearGradient(begin: AlignmentDirectional.topStart, end: AlignmentDirectional.bottomEnd, colors: [Color(0xFF3A2C24), Color(0xFF1E1611)]),
        borderRadius: BorderRadius.circular(24),
        boxShadow: const [BoxShadow(color: Color(0x382B211B), blurRadius: 24, offset: Offset(0, 10))],
      ),
      child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Row(children: [
          const Expanded(child: Text('الإجمالي', style: TextStyle(color: Color(0xFFD9CCBF), fontSize: 15))),
          Text(count, style: const TextStyle(color: Color(0xFFD9CCBF), fontSize: 14)),
        ]),
        AnimatedSwitcher(
          duration: const Duration(milliseconds: 160),
          layoutBuilder: (current, _) => current ?? const SizedBox(),
          child: SizedBox(key: ValueKey('${_total.money}${_cart.length}'), width: double.infinity, child: money),
        ),
        AnimatedSize(
          duration: const Duration(milliseconds: 180),
          alignment: Alignment.topCenter,
          child: label.isEmpty
              ? const SizedBox(width: double.infinity)
              : Padding(
                  padding: const EdgeInsets.only(top: 12),
                  child: Container(
                    padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
                    decoration: BoxDecoration(color: Colors.white.withAlpha(22), borderRadius: BorderRadius.circular(14)),
                    child: Row(children: [
                      Expanded(child: Text(label, style: TextStyle(color: color, fontSize: 17, fontWeight: FontWeight.w700))),
                      Text(amount.money, textDirection: TextDirection.ltr, style: TextStyle(color: color, fontSize: 27, fontWeight: FontWeight.w700)),
                    ]),
                  ),
                ),
        ),
      ]),
    );
  }

  /// زبون دفع دولار: بيتحوّل بسعر الصرف من الإعدادات وبينكتب بالمستلم.
  Widget _dollars() => Padding(
        padding: const EdgeInsetsDirectional.only(end: 6),
        child: PopupMenuButton<String>(
          key: const Key('dollars'),
          tooltip: 'دفع بالدولار',
          onSelected: (d) => setState(() => _received.text = '${(Dec.parse(d) * _store.dollarRate).round(3)}'),
          itemBuilder: (context) => [
            for (final d in const ['1', '5', '10', '20', '50', '100'])
              PopupMenuItem(value: d, child: Text('\u2066\$$d\u2069 = ${(Dec.parse(d) * _store.dollarRate).round(3).money} د.أ')),
          ],
          child: const Padding(padding: EdgeInsets.all(10), child: Icon(Icons.attach_money, size: 22, color: AppColors.ink2)),
        ),
      );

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
