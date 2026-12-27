// انقطاع نت طويل: مئات البيعات الكبيرة والنت مفصول كليًا، والبرنامج بينسكّر بالنص، والأسعار بتتغيّر بالسيرفر، وبعدها النت بيرجع متقطّع.
// نفس تشغيل live_server_test. OFFSET_FILE (اختياري) = ملف libfaketime للسيرفر، وOUTAGE_HOURS كم ساعة "بيمضي" بالانقطاع.
import 'dart:convert';
import 'dart:io';
import 'dart:math';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:spkt_core/spkt_core.dart';
import 'package:supermarket_cashier_mobile/src/cashier_store.dart';
import 'package:supermarket_cashier_mobile/src/models.dart';

import 'fake_server.dart';
import 'live_shop.dart';

const _run = bool.fromEnvironment('RUN_API_TESTS');
const _seed = int.fromEnvironment('SEED', defaultValue: 1);
const _sales = int.fromEnvironment('SALES', defaultValue: 400);
const _hours = int.fromEnvironment('OUTAGE_HOURS');
const _offsetFile = String.fromEnvironment('OFFSET_FILE');

enum _Net { up, down, flapping }

class _Cable extends http.BaseClient {
  final _inner = http.Client();
  final Random random;
  _Net state = _Net.up;
  int reached = 0, failed = 0, replyLost = 0;
  _Cable(this.random);
  @override
  Future<http.StreamedResponse> send(http.BaseRequest request) async {
    final roll = state == _Net.flapping ? random.nextInt(10) : 9;
    if (state == _Net.down || roll < 3) {
      failed++;
      throw http.ClientException('no network');
    }
    final r = await http.Response.fromStream(await _inner.send(request));
    reached++;
    // تجديد الجلسة مستثنى: ضياع رده بيطلّع الكاشير لشاشة الدخول (مفحوص لحاله).
    if (roll < 5 && !request.url.path.endsWith('/refresh')) {
      replyLost++;
      throw http.ClientException('reply lost');
    }
    return http.StreamedResponse(Stream.value(r.bodyBytes), r.statusCode, headers: r.headers);
  }
}

typedef _Sold = ({Dec total, Dec paid, bool cash, DateTime at, bool offline});

void main() {
  test('انقطاع طويل وبيع كثير: ولا بيعة ضاعت ولا تكررت ولا تغيّر مبلغها', skip: _run ? false : 'بدّه سيرفر شغّال', timeout: const Timeout(Duration(minutes: 9)), () async {
    TestWidgetsFlutterBinding.ensureInitialized();
    HttpOverrides.global = null;
    freshDevice(signedIn: false, server: ApiClient.builtInUrl);
    final random = Random(_seed), tag = '${DateTime.now().microsecondsSinceEpoch}$_seed';
    final admin = LiveAdmin();
    await admin.login();
    // مخزون قليل عمدًا: البيع بالانقطاع بينزّله تحت الصفر.
    final (:branch, :links) = await openLiveShop(admin, random, tag, stock: 600);
    final net = _Cable(random);

    Future<CashierStore> openApp({bool login = false}) async {
      final api = ApiClient(appType: 'Cashier', clientName: 'CashierMobile', httpClient: net);
      await api.restore();
      if (login) await api.login('m$tag', 'Fake-Cash-12345');
      final store = CashierStore(api);
      await store.start();
      return store;
    }

    var store = await openApp(login: true);
    await store.sync();
    expect(store.syncError, isNull);
    final cash = store.paymentMethods.firstWhere((m) => m.isCash), visa = store.paymentMethods.firstWhere((m) => !m.isCash);
    final sold = <String, _Sold>{}, units = <String, Dec>{};
    var slowest = Duration.zero;

    Future<void> sell(int count, {required bool offline, int biggest = 40}) async {
      for (var n = 0; n < count; n++) {
        final lines = <CartLine>[
          for (final p in ([...store.products]..shuffle(random)).take(1 + random.nextInt(10)))
            store.newLine(p, p.units[random.nextInt(3) == 0 ? 1 : 0], random.nextInt(4) == 0 ? Dec.parse('${random.nextInt(9)}.${1 + random.nextInt(999)}') : Dec.json(1 + random.nextInt(biggest)))!
        ];
        final id = newRequestId(), total = sumDec(lines.map((l) => l.total)), useCash = random.nextInt(4) != 0, at = store.now();
        final watch = Stopwatch()..start();
        final r = await store.sell(lines: lines, method: useCash ? cash : visa, paid: total, cartId: id);
        if (watch.elapsed > slowest) slowest = watch.elapsed;
        if (offline) expect(r.sent, isFalse);
        sold[id] = (total: total, paid: total, cash: useCash, at: at, offline: offline);
        for (final l in lines) {
          units[l.product.id] = (units[l.product.id] ?? Dec.zero) + l.quantity * l.unit.factor;
        }
      }
    }

    await sell(20, offline: false);
    expect(store.pending, isEmpty);

    // ===== النت بينفصل =====
    net.state = _Net.down;
    final part = _sales ~/ 4;
    await sell(part, offline: true);
    await store.recordDrawerOpen('فكة');

    // السيرفر بيكمّل بلانا: أسعار بتتغيّر، والإدارة بتقفّل الصندوق بنص الانقطاع.
    for (final (id, link, price) in links.take(8)) {
      await admin.post('/products/$id/branches/$link/price-change-requests', {'requestedPrice': (price * (80 + random.nextInt(60)) ~/ 100) / 1000});
    }
    Future<Map<String, dynamic>> close() async => await admin.post('/cash-closings', {
          'branchId': branch, 'businessDate': store.now().toIso8601String().substring(0, 10), 'countedCash': 0, 'countedDetails': [], 'clientRequestId': newRequestId(), //
        });
    final closings = [Dec.json((await close())['expectedCash'])];

    // البرنامج بينسكّر فجأة والنت لسا مفصول، 3 مرات: كل البيعات لازم ترجع من الجهاز.
    for (var restart = 0; restart < 3; restart++) {
      final waiting = {for (final s in store.pending) s.id};
      store.dispose();
      store = await openApp();
      expect({for (final s in store.pending) s.id}, waiting);
      expect(store.products, hasLength(12));
      await sell(part, offline: true, biggest: restart == 1 ? 900 : 40); // جولة منهم بيعات بالجملة
      await store.recordDrawerOpen(null);
    }
    expect(store.pending, hasLength(part * 4));
    expect(store.waitingDrawerOpens, 4);
    final offlineTotal = sumDec(store.pending.map((s) => s.total));
    final slowestOffline = slowest;

    if (_hours > 0) {
      final f = File(_offsetFile);
      f.writeAsStringSync('${int.parse(f.readAsStringSync().trim()) + _hours * 3600}\n');
      final before = store.now();
      while (true) {
        await admin.login();
        final server = parseUtc((await admin.get('/system/time-settings'))['serverUtcNow']);
        if (server.difference(before) > Duration(hours: _hours, minutes: -5)) break;
        await Future<void>.delayed(const Duration(milliseconds: 300));
      }
      await admin.login();
    }

    // ===== النت بيرجع متقطّع، والكاشير بيكمّل بيع وقت ما الطابور عم ينبعت =====
    net.state = _Net.flapping;
    final drain = Stopwatch()..start();
    if (_hours >= 7 * 24) {
      // أسبوع بلا نت: الجلسة خلصت، وبيدخل من جديد. البيعات بتستنى على الجهاز.
      net.state = _Net.up;
      await store.sync();
      expect(store.api.session, isNull);
      store.dispose();
      store = await openApp(login: true);
      net.state = _Net.flapping;
    }
    for (var i = 0; i < 6; i++) {
      unawaited(store.sync());
      await sell(5, offline: false);
    }
    net.state = _Net.up;
    await store.sync();
    await store.sync();
    drain.stop();
    expect(store.pending.map((s) => '${s.lastError}'), isEmpty);
    expect(store.waitingDrawerOpens, 0);

    // ===== الحساب: كل بيعة عند السيرفر مرة وحدة، بمبلغها ووقتها =====
    final seen = <String, dynamic>{};
    for (var page = 1;; page++) {
      final r = await admin.get('/sales?branchId=$branch&pageNumber=$page&pageSize=200');
      for (final i in r['items']) {
        seen[i['id'] ?? i['saleInvoiceId']] = i;
      }
      if (seen.length >= r['totalCount'] || (r['items'] as List).isEmpty) break;
    }
    expect(seen, hasLength(sold.length), reason: 'ولا بيعة ضاعت ولا انسجّلت مرتين');
    // المبلغ لكل بيعة: إعادة إرسالها بترجّع الفاتورة الأصلية.
    expect(sumDec(seen.values.map((i) => Dec.json(i['totalAmount']))), sumDec(sold.values.map((s) => s.total)));
    closings.add(Dec.json((await close())['expectedCash']));
    expect(sumDec(closings), sumDec(sold.values.where((s) => s.cash).map((s) => s.paid)), reason: 'الكاش المتوقع = كاش كل البيعات');
    if (const String.fromEnvironment('OUT') case final out when out.isNotEmpty) {
      File(out).writeAsStringSync(jsonEncode({
        'branch': branch, //
        'units': units.map((k, v) => MapEntry(k, '$v')),
        'sales': {for (final e in sold.entries) e.key: {'total': '${e.value.total}', 'at': e.value.at.toIso8601String(), 'offline': e.value.offline}},
      }));
    }
    // ignore: avoid_print
    print('OUTAGE OK sales=${sold.length} offline=${part * 4} worth=${offlineTotal.money} biggest=${sold.values.map((s) => s.total).reduce((a, b) => a > b ? a : b).money} '
        'slowestSale=${slowestOffline.inMilliseconds}ms drain=${drain.elapsed.inSeconds}s failed=${net.failed} replyLost=${net.replyLost} closings=${closings.map((c) => c.money).toList()}');
    store.dispose();
  });
}

void unawaited(Future<void> f) {}
