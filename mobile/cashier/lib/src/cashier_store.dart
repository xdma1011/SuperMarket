import 'dart:async';
import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:spkt_core/spkt_core.dart';

import 'models.dart';

/// كل بيانات الكاشير: الأصناف على الجهاز، الساعة الموثوقة، وطابور البيعات. نفس قواعد كاشير ويندوز:
/// البيعة بتنحفظ على الجهاز قبل أي إرسال، وبتضل بالطابور لحد ما السيرفر يأكدها، ونفس المفتاح بيمنع التكرار.
class CashierStore extends ChangeNotifier {
  static const _salePrefix = 'sale.';
  static const syncEvery = Duration(seconds: 60);

  final ApiClient api;
  final DeviceStore disk;
  CashierStore(this.api, {DeviceStore? disk}) : disk = disk ?? DeviceStore();

  List<Product> products = [];
  final _byBarcode = <String, (Product, ProductUnit)>{};
  int? catalogVersion;
  List<PaymentMethod> paymentMethods = [];
  List<PendingSale> pending = [];
  bool online = false, syncing = false;
  String? syncError;
  Timer? _timer;
  bool _disposed = false;

  // ===== الساعة: وقت السيرفر + الوقت اللي مضى، مش ساعة الجهاز (ممكن تكون غلط، وهي بتحدد شهر الربح) =====
  Duration _offset = Duration.zero;
  DateTime? _serverAtSync;
  final _sinceSync = Stopwatch();
  DateTime _highWater = DateTime.utc(2000);

  DateTime now() {
    final t = _serverAtSync?.add(_sinceSync.elapsed) ?? DateTime.now().toUtc().add(_offset);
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
      _useCatalog(catalog['version'], [for (final row in catalog['products']) unpackProduct(row)]);
    }
    await _loadPending();
    notifyListeners();
    _timer = Timer.periodic(syncEvery, (_) => sync());
    unawaited(sync());
  }

  @override
  void dispose() {
    _disposed = true;
    _timer?.cancel();
    super.dispose();
  }

  @override
  void notifyListeners() {
    if (!_disposed) super.notifyListeners();
  }

  void _useCatalog(int version, List<dynamic> rows) {
    products = [for (final p in rows) Product.fromJson(p)];
    catalogVersion = version;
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

  static String _fold(String s) => s
      .toLowerCase()
      .replaceAll(RegExp('[أإآ]'), 'ا')
      .replaceAll('ة', 'ه')
      .replaceAll('ى', 'ي')
      .replaceAll(RegExp('[\u064B-\u0652]'), '');

  List<Product> search(String text) {
    final words = _fold(text).split(RegExp(r'\s+')).where((w) => w.isNotEmpty).toList();
    return products
        .where((p) => p.available && words.every((w) => _fold(p.name).contains(w) || p.units.any((u) => u.barcodes.any((b) => b.startsWith(w)))))
        .take(60)
        .toList();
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
    for (final key in const ['catalog', 'paymentMethods', 'clock']) {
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
    try {
      final watch = Stopwatch()..start();
      final time = await api.get('/system/time-settings');
      final server = parseUtc(time['serverUtcNow']).add(watch.elapsed ~/ 2);
      _serverAtSync = server;
      _sinceSync
        ..reset()
        ..start();
      _offset = server.difference(DateTime.now().toUtc());
      _highWater = server;
      await _saveClock();
      online = true;
      await sendPending();
      await _syncCatalog();
      final methods = await api.get('/payment-methods') as List;
      if (methods.isNotEmpty) {
        paymentMethods = [for (final m in methods) PaymentMethod.fromJson(m)];
        await disk.writeJson('paymentMethods', paymentMethods);
      }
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

  Future<void> _saveClock() => disk.writeJson('clock', {'offsetMs': _offset.inMilliseconds, 'highWater': _highWater.toIso8601String()});

  Future<int> _remoteVersion() async => (await api.get('/cashier-sync/catalog-version'))['version'];

  Future<void> _syncCatalog() async {
    var version = await _remoteVersion();
    if (version == catalogVersion) return;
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
        return;
      }
      version = after; // الأسعار تغيّرت بنص السحب: خليط نسختين، بنعيد.
    }
  }

  // ===== البيع =====
  /// بترجّع true لو السيرفر أكدها هلق، false لو ضلت بالطابور. بترمي بس لو ما انحفظت على الجهاز (السلة لازم تضل).
  Future<bool> sell({required List<CartLine> lines, required PaymentMethod? method, required Dec paid, String? customerId, bool credit = false}) async {
    final soldAt = now(), id = newRequestId();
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
    _highWater = soldAt;
    unawaited(_saveClock().catchError((_) {}));
    notifyListeners();
    // البيعة محفوظة: من هون ولا خطأ بيطلع للشاشة كأنها ما انحفظت (الكاشير بيبيع مرتين). وسيرفر بطيء ما بيوقّف الدور، بتكمّل بالخلفية.
    await sendPending().timeout(const Duration(seconds: 5), onTimeout: () {}).catchError((Object e) => debugPrint('send: $e'));
    return !pending.any((s) => s.id == id);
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
      try {
        await api.post('/sales', sale.payload);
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
