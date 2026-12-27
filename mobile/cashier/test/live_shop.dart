// محل كامل على سيرفر شغّال: فرع وكاشير وأصناف بعروض ودفعات. مشترك بين اختبارات السيرفر الحي.
import 'dart:convert';
import 'dart:math';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:spkt_core/spkt_core.dart';

const livePassword = String.fromEnvironment('ADMIN_PASSWORD');

/// links = (رقم الصنف، رقم ربطه بالفرع، سعره بالفلس). اسم الدخول m[tag] وكلمة السر Fake-Cash-12345.
Future<({String branch, List<(String, String, int)> links})> openLiveShop(LiveAdmin admin, Random random, String tag, {int stock = 200000}) async {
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
          {'productId': id, 'productUnitId': unit['id'] ?? unit['productUnitId'], 'quantity': stock, 'unitCost': price * 0.7 / 1000, if (batch) 'newBatchNumber': 'B$k', if (batch) 'newBatchExpiryDate': '2028-0${k + 1}-01'}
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
  return (branch: branch as String, links: links);
}

class LiveAdmin {
  final _client = http.Client();
  String? _token;

  Future<void> login() async => _token = (await post('/auth/login', {'username': 'admin', 'password': livePassword, 'appType': 'Admin'}))['accessToken'];
  Future<dynamic> get(String path) => _read(_client.get(Uri.parse('${ApiClient.builtInUrl}$path'), headers: _headers), path);
  Future<dynamic> post(String path, Object body) => _read(_client.post(Uri.parse('${ApiClient.builtInUrl}$path'), headers: _headers, body: jsonEncode(body)), path);
  Map<String, String> get _headers => {'Content-Type': 'application/json', if (_token != null) 'Authorization': 'Bearer $_token'};

  Future<dynamic> _read(Future<http.Response> call, String path) async {
    final r = await call;
    if (r.statusCode >= 300) fail('$path ${r.statusCode} ${r.body}');
    return r.body.isEmpty ? null : jsonDecode(r.body);
  }
}
