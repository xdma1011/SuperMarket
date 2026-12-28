import 'dart:async';
import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:spkt_core/spkt_core.dart';

import 'models.dart';
import 'order_bell.dart';
import 'printer.dart';
import 'product_search.dart';

/// كل بيانات الكاشير: الأصناف على الجهاز، الساعة الموثوقة، وطابور البيعات. نفس قواعد كاشير ويندوز:
/// البيعة بتنحفظ على الجهاز قبل أي إرسال، وبتضل بالطابور لحد ما السيرفر يأكدها، ونفس المفتاح بيمنع التكرار.
class CashierStore extends ChangeNotifier {
  static const _salePrefix = 'sale.', _heldPrefix = 'held.', _drawerPrefix = 'drawer.', _reportPrefix = 'cartReport.', _cartKey = 'cart';
  static const syncEvery = Duration(seconds: 60), ordersEvery = Duration(seconds: 20);

  final ApiClient api;
  final DeviceStore disk;
  late final printer = ReceiptPrinter(disk);
  final DateTime Function() _deviceClock;
  final Future<void> Function() _ring;
  CashierStore(this.api, {DeviceStore? disk, DateTime Function()? deviceClock, Future<void> Function()? ring})
      : _ring = ring ?? ringNewOrder,
        disk = disk ?? DeviceStore(),
        _deviceClock = deviceClock ?? DateTime.now;

  List<Product> products = [];
  final _byBarcode = <String, (Product, ProductUnit)>{};
  int? catalogVersion;
  List<PaymentMethod> paymentMethods = [];
  List<PendingSale> pending = [];

  /// فواتير على جنب (زبون بدّه يبدّل صنف والدور واقف). محفوظة على الجهاز، بلا علاقة بالسيرفر.
  List<HeldCart> held = [];

  /// فتحات درج لسا ما وصلت للسيرفر.
  int waitingDrawerOpens = 0;

  /// لرأس الفاتورة المطبوعة وأزرار الدولار - آخر إشي وصل من السيرفر.
  String? shopName;
  Dec dollarRate = Dec.parse('0.71');
  bool online = false, syncing = false;
  String? syncError;
  Timer? _timer, _ordersTimer;
  bool _disposed = false;

  // ===== طلبات تطبيق الزبائن: بنت بس، وبنسأل السيرفر كل شوي =====
  List<dynamic> orders = [];
  List<dynamic> get newOrders => [for (final o in orders) if (o['status'] == 1) o];
  final _rung = <String>{};
  DateTime _lastRing = DateTime(2000);
  Future<void>? _ordersRun;

  Future<void> refreshOrders() => _ordersRun ??= _loadOrders().whenComplete(() => _ordersRun = null);

  Future<void> _loadOrders() async {
    if (_disposed || api.session?.branchId == null) return;
    try {
      orders = (await api.get('/orders', {'branchId': branchId, 'pageNumber': 1, 'pageSize': 100}))['items'];
    } on ApiException catch (e) {
      return debugPrint('orders: $e'); // بلا نت: آخر قائمة بتضل
    }
    if (_disposed) return;
    // بيرن لما يوصل طلب، وبيرجع يرن كل دقيقة لحد ما حدا يرد عليه.
    final waiting = [for (final o in newOrders) o['id'] as String], fresh = waiting.where((id) => !_rung.contains(id)).isNotEmpty;
    _rung.addAll(waiting);
    if (waiting.isNotEmpty && (fresh || DateTime.now().difference(_lastRing) >= const Duration(minutes: 1))) {
      _lastRing = DateTime.now();
      unawaited(_ring());
    }
    notifyListeners();
  }

  // ===== الساعة: وقت السيرفر + الوقت اللي مضى، مش ساعة الجهاز (ممكن تكون غلط، وهي بتحدد شهر الربح) =====
  Duration _offset = Duration.zero;
  DateTime? _serverAtSync;
  final _sinceSync = Stopwatch();
  DateTime _highWater = DateTime.utc(2000);

  DateTime now() {
    final byDevice = _deviceClock().toUtc().add(_offset);
    var t = _serverAtSync?.add(_sinceSync.elapsed) ?? byDevice;
    // عدّاد أندرويد بيوقف والتلفون نايم: بيعة بلا نت بعد نومة ساعتين كانت بتنختم بوقت أقدم بساعتين. على الكمبيوتر العدّاد بيكمّل، فما بنلمس ساعته.
    // ساعة تلفون مقدَّمة بالقصد ما بتفيد: وقت بعد الوصول السيرفر بيرفضه وبيعلّم البيعة (SaleTimeRules).
    if (defaultTargetPlatform == TargetPlatform.android && byDevice.isAfter(t.add(const Duration(minutes: 1)))) t = byDevice;
    return t.isBefore(_highWater) ? _highWater : t;
  }

  String get branchId => api.session!.branchId!;

  Future<void> start() async {
    final clock = await disk.readJson('clock');
    if (clock != null) {
      _offset = Duration(milliseconds: clock['offsetMs']);
      _highWater = DateTime.parse(clock['highWater']);
    }
    final methods = await disk.readJson('paymentMethods');
    if (methods != null) paymentMethods = [for (final m in methods) PaymentMethod.fromJson(m)];
    final catalog = await disk.readJson('catalog');
    // أصناف فرع تاني (كاشير انتقل) = أسعار غلط: بنستنى مزامنة.
    if (catalog != null && catalog['branchId'] == branchId) {
      // محفوظ من نسخة قبل التصنيف: بنشتغل عليه، وبينسحب من جديد أول ما يجي النت.
      _refetch = (catalog['products'] as List).any((row) => unpackProduct(row)['categoryName'] == null);
      _useCatalog(catalog['version'], [for (final row in catalog['products']) unpackProduct(row)]);
    }
    final shop = await disk.readJson('shop');
    if (shop != null) _useShop(shop);
    try {
      _sold = Map<String, int>.from(await disk.readJson(_soldKey) ?? const {});
    } catch (_) {}
    await printer.load();
    await _loadPending();
    await _loadHeld();
    await _loadCart();
    waitingDrawerOpens = (await disk.keys(_drawerPrefix)).length;
    notifyListeners();
    _timer = Timer.periodic(syncEvery, (_) => sync());
    _ordersTimer = Timer.periodic(ordersEvery, (_) => refreshOrders());
    unawaited(refreshOrders());
    unawaited(sync());
  }

  @override
  void dispose() {
    _disposed = true;
    _timer?.cancel();
    _ordersTimer?.cancel();
    super.dispose();
  }

  @override
  void notifyListeners() {
    if (!_disposed) super.notifyListeners();
  }

  void _useCatalog(int version, List<dynamic> rows) {
    products = [for (final p in rows) Product.fromJson(p)];
    catalogVersion = version;
    _index = ProductSearch(products);
    _byBarcode.clear();
    for (final p in products) {
      for (final u in p.units) {
        for (final b in u.barcodes) {
          _byBarcode[b] = (p, u);
        }
      }
    }
  }

  (Product, ProductUnit)? findBarcode(String code) => _byBarcode[code.trim()];

  var _index = ProductSearch(const []);
  ({List<Product> items, bool more}) find(String text) => _index.find(text, _sold);
  List<Product> search(String text) => find(text).items;

  // ===== الأكثر بيعًا على هالجهاز: لترتيب البحث بس. بينحفظ مع المزامنة، مش مع كل بيعة =====
  static const _soldKey = 'sold';
  Map<String, int> _sold = {};
  bool _soldDirty = false;

  void _countSold(List<CartLine> lines) {
    for (final l in lines) {
      _sold[l.product.id] = (_sold[l.product.id] ?? 0) + 1;
    }
    if (_sold.values.any((n) => n > 1000)) _sold = _sold.map((k, n) => MapEntry(k, n ~/ 2)); // الجديد بيقدر يلحق القديم
    _soldDirty = true;
  }

  Future<void> _saveSold() async {
    if (!_soldDirty) return;
    _soldDirty = false;
    try {
      await disk.writeJson(_soldKey, _sold);
    } catch (e) {
      debugPrint('sold: $e');
    }
  }

  CartLine? newLine(Product p, ProductUnit u, Dec quantity) {
    Batch? batch;
    if (p.batchTracked) {
      // الأقرب انتهاء وفيه كمية؛ وإلا أي دفعة (نسمح ونعلّم، السيرفر هو الحكم).
      batch = p.batches.where((b) => b.available >= quantity * u.factor).firstOrNull ?? p.batches.firstOrNull;
      if (batch == null) return null;
    }
    return CartLine(product: p, unit: u, quantity: quantity, catalogVersion: catalogVersion!, batch: batch, promotion: p.promotionAt(now()));
  }

  // ===== تغيير السيرفر =====
  static Future<int> waitingOn(DeviceStore disk) async => (await disk.keys(_salePrefix)).length;

  /// أصناف وأسعار وساعة السيرفر القديم. البيعات المعلّقة ما بتنمسح أبدًا.
  static Future<void> forgetServer(DeviceStore disk) async {
    for (final key in const ['catalog', 'paymentMethods', 'clock', 'shop', _soldKey]) {
      await disk.remove(key);
    }
  }

  // ===== المزامنة =====
  Future<void>? _syncRun;
  Future<void> sync() => _syncRun ??= _sync().whenComplete(() => _syncRun = null);

  Future<void> _sync() async {
    if (_disposed || api.session == null) return;
    syncing = true;
    notifyListeners();
    await _saveSold();
    try {
      final watch = Stopwatch()..start();
      final time = await api.get('/system/time-settings');
      final server = parseUtc(time['serverUtcNow']).add(watch.elapsed ~/ 2);
      _serverAtSync = server;
      _sinceSync
        ..reset()
        ..start();
      _offset = server.difference(_deviceClock().toUtc());
      _highWater = server;
      await _saveClock();
      online = true;
      await sendPending();
      await _sendDrawerOpens();
      await _sendReports();
      await _syncCatalog();
      final methods = await api.get('/payment-methods') as List;
      if (methods.isNotEmpty) {
        paymentMethods = [for (final m in methods) PaymentMethod.fromJson(m)];
        await disk.writeJson('paymentMethods', paymentMethods);
      }
      await _syncShop();
      syncError = null;
    } on ApiException catch (e) {
      if (e.isOffline) online = false;
      syncError = e.message;
    } catch (e) {
      syncError = 'ما انحفظت الأصناف على الجهاز (المساحة ممكن خلصت).';
      debugPrint('sync: $e');
    } finally {
      syncing = false;
      notifyListeners();
    }
  }

  void _useShop(Map<String, dynamic> j) {
    shopName = j['name'];
    final rate = Dec.json(j['dollarRate']);
    if (rate.isPositive) dollarRate = rate;
  }

  DateTime? _shopSyncedAt;

  /// اسم المحل وسعر الدولار نادرًا بيتغيّروا: مرة بالساعة بتكفي. وهم زينة، فما بيفشّلوا المزامنة.
  Future<void> _syncShop() async {
    if (_shopSyncedAt != null && DateTime.now().difference(_shopSyncedAt!) < const Duration(hours: 1)) return;
    try {
      final shop = {
        'name': (await api.get('/cashier-sync/store-branding'))['storeName'],
        'dollarRate': '${Dec.json((await api.get('/cashier-sync/payment-settings'))['usdToJodExchangeRate'])}',
      };
      _useShop(shop);
      await disk.writeJson('shop', shop);
      _shopSyncedAt = DateTime.now();
    } on ApiException catch (e) {
      debugPrint('shop: $e');
    }
  }

  Future<void> _saveClock() => disk.writeJson('clock', {'offsetMs': _offset.inMilliseconds, 'highWater': _highWater.toIso8601String()});

  Future<int> _remoteVersion() async => (await api.get('/cashier-sync/catalog-version'))['version'];

  bool _refetch = false;
  Future<void> _syncCatalog() async {
    var version = await _remoteVersion();
    if (version == catalogVersion && !_refetch) return;
    for (var attempt = 0; attempt < 3; attempt++) {
      final rows = <dynamic>[];
      for (var page = 1;; page++) {
        final r = await api.get('/cashier-sync/catalog-page', {'branchId': branchId, 'pageNumber': page, 'pageSize': 200});
        rows.addAll(r['items']);
        if ((r['items'] as List).isEmpty || rows.length >= r['totalCount']) break;
      }
      final after = await _remoteVersion();
      if (after == version) {
        // مفتاح واحد = يا كله يا ولا إشي: ما بينقرا سعر جديد مع رقم نسخة قديم.
        await disk.writeJson('catalog', {'version': version, 'branchId': branchId, 'products': [for (final row in rows) packProduct(row)]});
        _useCatalog(version, rows);
        _refetch = false;
        return;
      }
      version = after; // الأسعار تغيّرت بنص السحب: خليط نسختين، بنعيد.
    }
  }

  // ===== البيع =====
  /// sent = السيرفر أكدها هلق (مع رقم الفاتورة)، وإلا ضلت بالطابور. بترمي بس لو ما انحفظت على الجهاز (السلة لازم تضل).
  /// [onSaved] لحظة ما انحفظت: من بعدها السلة لازم تفضى، لأن أي تعليق إلها كان رح يخليها تنباع مرتين.
  Future<({bool sent, String number})> sell(
      {required List<CartLine> lines,
      required PaymentMethod? method,
      required Dec paid,
      String? customerId,
      String? customerPhone,
      String? preparedOrderId,
      bool credit = false,
      String? cartId,
      void Function()? onSaved}) async {
    // البيعة بتاخد رقم سلتها: هيك بنعرف بعد انقطاع كهربا إن السلة المحفوظة انباعت أصلًا.
    final soldAt = now(), id = cartId ?? newRequestId();
    final total = sumDec(lines.map((l) => l.total));
    final sale = PendingSale(
      id: id,
      branchId: branchId,
      soldAt: soldAt,
      total: total,
      paid: paid,
      payload: jsonEncode({
        'branchId': branchId,
        'clientRequestId': id,
        'occurredAtUtc': soldAt.toIso8601String(),
        'soldByUserId': api.session!.userId,
        'customerId': customerId,
        'allowCreditSale': credit,
        'customerPhone': customerPhone,
        'preparedOrderId': preparedOrderId,
        'invoiceLevelDiscountAmount': 0,
        'items': lines,
        'payments': [
          if (paid.isPositive) {'paymentMethodId': method!.id, 'amount': paid.toJson(), 'externalReference': null, 'clientRequestId': newRequestId()}
        ],
      }),
    );
    await disk.writeJson('$_salePrefix$id', sale);
    if (await disk.read('$_salePrefix$id') == null) throw StateError('البيعة ما انحفظت');
    pending.add(sale);
    _countSold(lines);
    onSaved?.call();
    _highWater = soldAt;
    unawaited(_saveClock().catchError((_) {}));
    notifyListeners();
    // البيعة محفوظة: من هون ولا خطأ بيطلع للشاشة كأنها ما انحفظت (الكاشير بيبيع مرتين). وسيرفر بطيء ما بيوقّف الدور، بتكمّل بالخلفية.
    await sendPending().timeout(const Duration(seconds: 5), onTimeout: () {}).catchError((Object e) => debugPrint('send: $e'));
    return (sent: !pending.any((s) => s.id == id), number: _numbers.remove(id) ?? id.substring(0, 8).toUpperCase());
  }

  /// رقم الفاتورة من رد السيرفر، للطباعة. بلا رد = أول 8 خانات من مفتاح البيعة.
  final _numbers = <String, String>{};

  // ===== السلة المفتوحة: بتنحفظ مع كل تغيير، فانقطاع كهربا بنص الفاتورة ما بيضيّعها =====
  /// سلة رجعت من آخر مرة، لحد ما الشاشة تاخدها.
  HeldCart? _restored;
  HeldCart? takeRestoredCart() {
    final cart = _restored;
    _restored = null;
    return cart;
  }

  HeldCart? _cartNow;
  String? _cartOnDisk;
  bool _cartDirty = false;
  Future<void>? _cartRun;

  /// null = السلة فضيت. كتابات ورا بعض (مسح سريع) بتنجمع: آخر حالة هي اللي بتنكتب. ما بترمي: فشلها ما بيوقّف البيع.
  Future<void> saveCart(HeldCart? cart) {
    _cartNow = cart;
    _cartDirty = true;
    return _cartRun ??= _writeCart();
  }

  Future<void> _writeCart() async {
    // لازم يخلص بعد ما saveCart تحفظ _cartRun: فشل فوري كان يخلّيه معلّق على كتابة منتهية للأبد.
    await null;
    try {
      while (_cartDirty) {
        _cartDirty = false;
        final cart = _cartNow;
        cart == null ? await disk.remove(_cartKey) : await disk.writeJson(_cartKey, cart);
        _cartOnDisk = cart?.id;
      }
    } catch (e) {
      debugPrint('cart: $e');
    } finally {
      _cartRun = null;
    }
  }

  Future<void> _loadCart() async {
    try {
      final j = await disk.readJson(_cartKey);
      if (j == null) return;
      final cart = HeldCart.fromJson(j);
      _cartOnDisk = cart.id;
      // الكهربا قطعت بين حفظ البيعة ومسح سلتها: انباعت، ما بترجع.
      if (pending.any((s) => s.id == cart.id)) return await saveCart(null);
      // قطعت بنص تعليق أو استرجاع: نفس السلة بمكانين، بنخلّي وحدة.
      for (final same in held.where((h) => h.id == cart.id).toList()) {
        await release(same);
      }
      if (cart.lines.isNotEmpty) _restored = cart;
    } catch (e) {
      debugPrint('cart: $e'); // سلة تالفة ما بتمنع فتح الكاشير
    }
  }

  // ===== الفواتير المعلّقة =====
  Future<void> hold(HeldCart open) async {
    final cart = HeldCart(id: open.id, at: open.at, lines: open.lines, customerPhone: open.customerPhone, orderId: open.orderId, note: open.note, label: open.label, held: open.snapshot);
    await disk.writeJson('$_heldPrefix${cart.id}', cart);
    held = [...held, cart];
    await saveCart(null);
    notifyListeners();
  }

  /// بترجع أو بتنحذف: بتنشال من الجهاز بالحالتين، فما بتضل بمكانين.
  Future<void> release(HeldCart cart) async {
    await disk.remove('$_heldPrefix${cart.id}');
    held = held.where((h) => h.id != cart.id).toList();
    notifyListeners();
  }

  Future<void> labelHeld(HeldCart cart, String text) async {
    final named = cart.withLabel(text.trim().isEmpty ? null : text.trim());
    await disk.writeJson('$_heldPrefix${cart.id}', named);
    held = [for (final h in held) h.id == cart.id ? named : h];
    notifyListeners();
  }

  /// حذف من القائمة: البلاغ بينحفظ على الجهاز قبل ما تختفي.
  Future<void> discardHeld(HeldCart cart) async {
    await reportHeld(cart.id, cart.snapshot, 'Discarded', label: cart.label);
    await release(cart);
  }

  /// معلّقة ما انتهت ببيع كامل ([outcome] زي HeldCartOutcome بالسيرفر). بينحفظ أول وبينبعت لما يجي النت، زي فتح الدرج.
  Future<void> reportHeld(String cartId, HeldSnapshot was, String outcome, {String? label, Dec? soldTotal}) async {
    await disk.writeJson('$_reportPrefix${newRequestId()}', {
      'cartId': cartId, 'branchId': branchId, 'outcome': outcome, 'total': was.total.toJson(), 'soldTotal': soldTotal?.toJson(), 'items': was.items, //
      'note': label, 'cashierUserId': api.session!.userId, 'heldAtUtc': was.at.toIso8601String(), 'occurredAtUtc': now().toIso8601String(),
    });
    unawaited(_sendReports().catchError((Object e) => debugPrint('held: $e')));
  }

  /// قبل التقفيل: اللي لسا معلّق بيتبلّغ عنه، وكل البلاغات بتوصل قبل ما تتسكّر الوردية.
  Future<void> reportLeftHeld() async {
    for (final h in [...held]) {
      await reportHeld(h.id, h.snapshot, 'LeftAtClosing', label: h.label);
    }
    await _sendReports();
    await _sendReports(); // اللي كان شغّال ممكن بلّش قبل آخر بلاغ
  }

  Future<void>? _reportRun;
  Future<void> _sendReports() => _reportRun ??= _sendQueued(_reportPrefix, '/cashier-sync/held-carts').whenComplete(() => _reportRun = null);

  Future<void> _loadHeld() async {
    held = [
      for (final key in await disk.keys(_heldPrefix))
        if (await disk.readJson(key) case final Map<String, dynamic> j) HeldCart.fromJson(j)
    ]..sort((a, b) => a.at.compareTo(b.at));
    // انعلّقت عند انتهاء الجلسة وهي عم تنباع بنفس اللحظة: البيعة هي الصح.
    for (final sold in held.where((h) => pending.any((s) => s.id == h.id)).toList()) {
      await release(sold);
    }
  }

  // ===== فتح الدرج بلا بيع: بينحفظ بوقته الفعلي أول، وبعدها بينبعت (نفس فكرة البيعة) =====
  Future<void> recordDrawerOpen(String? reason) async {
    final id = newRequestId();
    await disk.writeJson('$_drawerPrefix$id', {'branchId': branchId, 'reason': reason, 'clientRequestId': id, 'occurredAtUtc': now().toIso8601String()});
    waitingDrawerOpens++;
    notifyListeners();
    await _sendDrawerOpens().timeout(const Duration(seconds: 5), onTimeout: () {}).catchError((Object e) => debugPrint('drawer: $e'));
  }

  Future<void>? _drawerRun;
  Future<void> _sendDrawerOpens() => _drawerRun ??= _doSendDrawerOpens().whenComplete(() => _drawerRun = null);

  Future<void> _doSendDrawerOpens() async {
    await _sendQueued(_drawerPrefix, '/cash-drawer/open-events');
    waitingDrawerOpens = (await disk.keys(_drawerPrefix)).length;
    notifyListeners();
  }

  /// بلاغات محفوظة على الجهاز: كل واحد بينشال بس لما السيرفر يأكده.
  Future<void> _sendQueued(String prefix, String path) async {
    for (final key in await disk.keys(prefix)) {
      if (_disposed || api.session == null) return;
      final body = await disk.readJson(key);
      if (body == null) continue;
      try {
        await api.post(path, body);
        await disk.remove(key);
      } on ApiException catch (e) {
        debugPrint('$path: $e');
        if (const [0, 401, 426, 429].contains(e.status)) return;
      }
    }
  }

  Future<void> _loadPending() async {
    final loaded = <PendingSale>[];
    for (final key in await disk.keys(_salePrefix)) {
      final j = await disk.readJson(key);
      if (j != null) loaded.add(PendingSale.fromJson(j));
    }
    pending = loaded..sort((a, b) => a.soldAt.compareTo(b.soldAt));
  }

  // إرسال واحد بنفس اللحظة. طلب إجا وإحنا بنبعت = جولة كمان بعدها، عشان البيعة الجديدة ما تستنى دقيقة.
  Future<void> _sending = Future.value();
  Future<void> sendPending() => _sending = _sending.catchError((_) {}).then((_) => _send());

  Future<void> _send() async {
    for (final sale in [...pending]) {
      if (_disposed || api.session == null) return;
      // البيعة ما بتنبعت (وبالتالي ما بتنشال من الطابور) وسلتها لسا على الجهاز: لو قطعت الكهربا هون كانت السلة بترجع وبتنباع مرة تانية.
      if (_cartOnDisk == sale.id) {
        await saveCart(_cartNow?.id == sale.id ? null : _cartNow);
        if (_cartOnDisk == sale.id) return;
      }
      try {
        final reply = await api.post('/sales', sale.payload);
        if (reply is Map && reply['invoiceNumber'] is String) _numbers[sale.id] = reply['invoiceNumber'];
        await disk.remove('$_salePrefix${sale.id}');
        pending.remove(sale);
        online = true;
      } on ApiException catch (e) {
        // نت، جلسة، أو تحديث مطلوب: الكل رح يفشل لنفس السبب. رفض لبيعة معيّنة ما بيوقّف اللي وراها.
        final stop = const [0, 401, 426, 429].contains(e.status);
        if (e.isOffline) online = false;
        sale
          ..attempts += 1
          ..lastError = e.message
          ..rejected = !stop && e.status < 500;
        await disk.writeJson('$_salePrefix${sale.id}', sale);
        if (stop) break;
      } finally {
        notifyListeners();
      }
    }
  }

  /// حذف بيعة رفضها السيرفر: لازم السيرفر يستلم البلاغ أول، عشان ما تختفي بلا أثر عند الإدارة.
  Future<void> discard(PendingSale sale) async {
    await api.post('/cashier-sync/report-discarded-pending-sale', {
      'clientRequestId': sale.id,
      'branchId': sale.branchId,
      'createdAtLocal': sale.soldAt.toIso8601String(),
      'attemptCount': sale.attempts,
      'lastErrorMessage': sale.lastError,
    });
    await disk.remove('$_salePrefix${sale.id}');
    pending.remove(sale);
    notifyListeners();
  }
}
