// كود الكاشير الفعلي ضد سيرفر شغّال، بنت بيقطع كل شوي. بيشتغل بس مع:
//   flutter test test/live_server_test.dart --dart-define=RUN_API_TESTS=true --dart-define=API_BASE_URL=http://localhost:5000/api/v1 --dart-define=ADMIN_PASSWORD=...
// على قاعدة اختبار بس: بيعمل فرع وأصناف وفواتير.
import 'dart:convert';
import 'dart:io';
import 'dart:math';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:spkt_core/spkt_core.dart';
import 'package:supermarket_cashier_mobile/src/cashier_store.dart';
import 'package:supermarket_cashier_mobile/src/models.dart';

import 'fake_server.dart';

const _run = bool.fromEnvironment('RUN_API_TESTS');
const _password = String.fromEnvironment('ADMIN_PASSWORD');
const _phone = String.fromEnvironment('CUSTOMER_PHONE');
const _seed = int.fromEnvironment('SEED', defaultValue: 1);
const _sales = int.fromEnvironment('SALES', defaultValue: 300);

class _FlakyClient extends http.BaseClient {
  final _inner = http.Client();
  final Random random;
  bool flaky = false;
  int lostBefore = 0, lostAfter = 0;
  final saleReplies = <Map<String, dynamic>>[];
  _FlakyClient(this.random);

  @override
  Future<http.StreamedResponse> send(http.BaseRequest request) async {
    final roll = flaky ? random.nextInt(10) : 9;
    if (roll < 2) {
      lostBefore++;
      throw http.ClientException('no network');
    }
    final r = await http.Response.fromStream(await _inner.send(request));
    if (request.url.path.endsWith('/sales') && request.method == 'POST' && r.statusCode < 300) {
      final body = jsonDecode((request as http.Request).body);
      saleReplies.add({'id': body['clientRequestId'], ...jsonDecode(r.body)});
    }
    if (roll < 4) {
      lostAfter++;
      throw http.ClientException('reply lost');
    }
    return http.StreamedResponse(Stream.value(r.bodyBytes), r.statusCode, headers: r.headers);
  }
}

void main() {
  test('بيع وإرجاع وتقفيل: الكاشير = السيرفر بالفلس', skip: _run ? false : 'بدّه سيرفر شغّال', timeout: const Timeout(Duration(minutes: 5)), () async {
    TestWidgetsFlutterBinding.ensureInitialized();
    HttpOverrides.global = null;
    freshDevice(signedIn: false, server: ApiClient.builtInUrl);
    final random = Random(_seed), tag = '${DateTime.now().microsecondsSinceEpoch}$_seed';
    final admin = _Admin();
    await admin.login();
    final branch = (await admin.post('/branches', {'name': 'فرع موبايل $tag', 'code': 'M${tag.substring(tag.length - 9)}'}))['branchId'];
    final role = (await admin.get('/users/roles') as List).firstWhere((r) => '$r'.contains('Cashier') || '$r'.contains('كاشير'));
    await admin.post('/users', {
      'fullName': 'كاشير وهمي', 'username': 'm$tag', 'email': 'm$tag@example.test', 'password': 'Fake-Cash-12345', 'roleId': role['roleId'] ?? role['id'], 'branchId': branch, //
    });
    final category = (await admin.post('/product-categories', {'name': 'موبايل $tag'}))['categoryId'];
    final supplier = (await admin.post('/suppliers', {'name': 'مورد $tag'}))['supplierId'];
    final links = <(String, String, int)>[];
    final now = DateTime.now().toUtc();
    for (var i = 0; i < 12; i++) {
      final price = 100 + random.nextInt(6000), factor = [6, 12, 24][random.nextInt(3)], batch = i % 4 == 3;
      final id = (await admin.post('/products', {
        'name': 'صنف $tag $i', 'categoryId': category, 'isBatchTracked': batch, //
        'units': [
          {'unitName': 'حبة', 'conversionFactorToBase': 1, 'isBaseUnit': true},
          {'unitName': 'كرتونة', 'conversionFactorToBase': factor, 'isBaseUnit': false}
        ],
        'barcodes': [
          {'barcodeValue': '$tag$i', 'unitName': 'حبة'}
        ],
      }))['productId'];
      final link = await admin.post('/products/$id/branches', {'branchId': branch, 'sellingPrice': price / 1000, 'minimumStock': 0});
      links.add((id, link['productBranchId'] ?? link['id'], price));
      final unit = (await admin.get('/products/$id/units') as List).firstWhere((u) => '$u'.contains('حبة'));
      for (var k = 0; k < (batch ? 2 : 1); k++) {
        await admin.post('/purchase-invoices', {
          'branchId': branch, 'supplierId': supplier, //
          'items': [
            {'productId': id, 'productUnitId': unit['id'] ?? unit['productUnitId'], 'quantity': 200000, 'unitCost': price * 0.7 / 1000, if (batch) 'newBatchNumber': 'B$k', if (batch) 'newBatchExpiryDate': '2028-0${k + 1}-01'}
          ],
        });
      }
      if (i.isEven) {
        final bundle = 2 + random.nextInt(4);
        await admin.post('/products/$id/promotions', {
          'title': 'عرض $i', 'bundleQuantity': bundle, 'bundlePrice': (price * bundle * 0.83).round() / 1000, 'maxQuantityPerInvoice': i % 4 == 0 ? null : 20, //
          'startAtUtc': now.subtract(const Duration(hours: 1)).toIso8601String(), 'endAtUtc': now.add(const Duration(days: 3)).toIso8601String(), 'branchIds': [branch],
        });
      }
    }

    final net = _FlakyClient(random);
    final api = ApiClient(appType: 'Cashier', clientName: 'CashierMobile', httpClient: net);
    await api.restore();
    await api.login('m$tag', 'Fake-Cash-12345');
    final store = CashierStore(api);
    addTearDown(store.dispose);
    await store.start();
    await store.sync();
    expect(store.syncError, isNull);
    expect(store.products, hasLength(12));

    final cash = store.paymentMethods.firstWhere((m) => m.isCash), visa = store.paymentMethods.firstWhere((m) => !m.isCash);
    // حساب الزبون بينعمل من تطبيق الزبائن بس، فرقمه بينعطى من برّا. بلا رقم = بلا بيع بالدين.
    final customer = _phone.isEmpty ? null : await api.get('/sales/credit-customer', {'phone': _phone});
    final debtBefore = Dec.json(customer?['currentDebt']);

    final totals = <String, Dec>{}, paidById = <String, Dec>{};
    var cashIn = Dec.zero, creditSum = Dec.zero, priceChanges = 0;
    net.flaky = true;
    for (var n = 0; n < _sales; n++) {
      if (n % 25 == 24) {
        final (id, link, price) = links[random.nextInt(links.length)];
        await admin.post('/products/$id/branches/$link/price-change-requests', {'requestedPrice': (price * (90 + random.nextInt(25)) ~/ 100) / 1000});
        priceChanges++;
      }
      if (n % 10 == 0) await store.sync();
      final lines = <CartLine>[
        for (final p in ([...store.products]..shuffle(random)).take(1 + random.nextInt(5)))
          store.newLine(p, p.units[random.nextInt(5) == 0 ? 1 : 0], random.nextInt(3) == 0 ? Dec.parse('${random.nextInt(4)}.${(1 + random.nextInt(999)).toString().padLeft(3, '0')}') : Dec.json(1 + random.nextInt(14)))!
      ];
      final total = sumDec(lines.map((l) => l.total));
      final credit = customer != null && random.nextInt(8) == 0 && total.isPositive;
      final method = random.nextInt(4) == 0 ? visa : cash;
      final paid = credit ? Dec.mulDivRound(total, Dec.json(random.nextInt(3)), Dec.json(4), 3) : total;
      final before = store.pending.map((s) => s.id).toSet(), seen = net.saleReplies.length;
      await store.sell(lines: lines, method: method, paid: paid, customerId: credit ? customer!['customerId'] : null, credit: credit);
      final id = store.pending.where((s) => !before.contains(s.id)).firstOrNull?.id ?? net.saleReplies.skip(seen).last['id'] as String;
      totals[id] = total;
      paidById[id] = paid;
      if (method.id == cash.id) cashIn += paid;
      if (credit) creditSum += total - paid;
    }
    net.flaky = false;
    await store.sync();
    await store.sendPending();
    expect(store.pending.map((s) => s.lastError), isEmpty);

    final replies = <String, Map<String, dynamic>>{for (final r in net.saleReplies) r['id']: r};
    expect(replies.length, _sales);
    for (final e in replies.entries) {
      expect(Dec.json(e.value['totalAmount']), totals[e.key], reason: 'فاتورة ${e.value['invoiceNumber']}');
      expect(Dec.json(e.value['totalPaidAmount']), paidById[e.key]);
    }
    final page = await api.get('/sales', {'branchId': branch, 'pageNumber': 1, 'pageSize': 1});
    expect(page['totalCount'], _sales, reason: 'ولا بيعة انسجلت مرتين ولا ضاعت');
    Future<Dec> debtNow() async => customer == null ? Dec.zero : Dec.json((await api.get('/sales/credit-customer', {'phone': _phone}))['currentDebt']);
    expect(await debtNow(), debtBefore + creditSum);

    // إرجاعات جزئية متتالية: القيمة اللي بتبين للكاشير = اللي سجّلها السيرفر.
    var cashOut = Dec.zero, debtDown = Dec.zero, returns = 0;
    for (final r in replies.values.take(_sales ~/ 4)) {
      for (var round = 0; round < 2; round++) {
        final inv = await api.get('/sales/${r['saleInvoiceId']}');
        final open = [for (final i in inv['items']) if ((Dec.json(i['quantity']) - Dec.json(i['quantityReturned'])).isPositive) i];
        if (open.isEmpty) break;
        final item = open[random.nextInt(open.length)];
        final left = Dec.json(item['quantity']) - Dec.json(item['quantityReturned']);
        final q = random.nextBool() ? left : Dec.mulDivRound(left, Dec.one, Dec.json(3), 3);
        if (!q.isPositive) continue;
        final value = returnValue(net: Dec.json(item['netLineTotal']), sold: Dec.json(item['quantity']), returnedBefore: Dec.json(item['quantityReturned']), returning: q);
        final debt = value.min(Dec.json(inv['remainingDebt'])), back = value - debt;
        final refundable = [for (final m in inv['refundableByMethod']) (m['paymentMethodId'] as String, Dec.json(m['amount']))];
        final refunds = splitRefund(back, refundable.firstOrNull?.$1 ?? cash.id, refundable);
        final reply = await api.post('/returns', {
          'originalSaleInvoiceId': inv['id'], 'clientRequestId': newRequestId(), 'reason': 'Other', 'notes': null, //
          'items': [{'saleInvoiceItemId': item['saleInvoiceItemId'], 'quantity': q.toJson()}],
          'refunds': [for (final (id, a) in refunds) {'paymentMethodId': id, 'amount': a.toJson(), 'clientRequestId': newRequestId()}],
        });
        expect(Dec.json(reply['totalAmount']), value);
        expect(Dec.json(reply['totalRefundedAmount']), back);
        for (final (id, a) in refunds) {
          if (id == cash.id) cashOut += a;
        }
        debtDown += debt;
        returns++;
      }
    }
    expect(await debtNow(), debtBefore + creditSum - debtDown);

    // صفر زيادة بالرقم: السيرفر بيطلب إعادة العدّ بالكود اللي الشاشة بتستناه، وما بيحفظ إشي.
    await expectLater(
        api.post('/cash-closings', {
          'branchId': branch, 'businessDate': store.now().toLocal().toIso8601String().substring(0, 10), 'countedCash': 999990, 'countedDetails': [], //
          'breakdown': {'notes': [{'value': 50, 'count': 19999}], 'coins': 40, 'coinBags': 0}, 'warnOnLargeDifference': true, 'clientRequestId': newRequestId(),
        }),
        throwsA(isA<ApiException>().having((e) => e.code, 'code', 'CashClosing.RecountNeeded')));
    final closing = await api.post('/cash-closings', {
      'branchId': branch, 'businessDate': store.now().toLocal().toIso8601String().substring(0, 10), 'countedCash': (cashIn - cashOut).toJson(), //
      'countedDetails': [], 'pendingSalesCount': 0, 'pendingSalesAmount': 0, 'clientRequestId': newRequestId(),
    });
    // تقفيل أعمى: الكاشير ما بيوصله المتوقع ولا الفرق؛ الأدمن بيشوفهم.
    expect(closing.containsKey('expectedCash') || closing.containsKey('variance'), isFalse);
    final seen = ((await admin.get('/cash-closings?pageSize=50&sortDirection=desc'))['items'] as List).firstWhere((c) => c['id'] == closing['cashClosingId']);
    expect(Dec.json(seen['expectedCash']), cashIn - cashOut);
    expect(Dec.json(seen['variance']), Dec.zero);
    // ignore: avoid_print
    print('LIVE OK sales=$_sales returns=$returns priceChanges=$priceChanges lostBefore=${net.lostBefore} lostAfter=${net.lostAfter} debt=${(creditSum - debtDown).money} cash=${(cashIn - cashOut).money}');
  });
}

class _Admin {
  final _client = http.Client();
  String? _token;

  Future<void> login() async => _token = (await post('/auth/login', {'username': 'admin', 'password': _password, 'appType': 'Admin'}))['accessToken'];
  Future<dynamic> get(String path) => _read(_client.get(Uri.parse('${ApiClient.builtInUrl}$path'), headers: _headers), path);
  Future<dynamic> post(String path, Object body) => _read(_client.post(Uri.parse('${ApiClient.builtInUrl}$path'), headers: _headers, body: jsonEncode(body)), path);
  Map<String, String> get _headers => {'Content-Type': 'application/json', if (_token != null) 'Authorization': 'Bearer $_token'};

  Future<dynamic> _read(Future<http.Response> call, String path) async {
    final r = await call;
    if (r.statusCode >= 300) fail('$path ${r.statusCode} ${r.body}');
    return r.body.isEmpty ? null : jsonDecode(r.body);
  }
}
