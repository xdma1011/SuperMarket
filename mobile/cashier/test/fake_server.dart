import 'dart:convert';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:shared_preferences_platform_interface/in_memory_shared_preferences_async.dart';
import 'package:shared_preferences_platform_interface/shared_preferences_async_platform_interface.dart';
import 'package:spkt_core/spkt_core.dart';

http.Response reply(Object? body, [int status = 200]) =>
    http.Response.bytes(utf8.encode(body == null ? '' : jsonEncode(body)), status, headers: {'content-type': 'application/json'});

Map<String, dynamic> product(String id, String name, num price, {List<dynamic>? units, List<dynamic> promotions = const [], List<dynamic> batches = const [], bool batchTracked = false, bool available = true, String category = 'تجربة', String? barcode}) => {
      'productId': id, 'name': name, 'categoryName': category, 'sellingPrice': price, 'isAvailableForSale': available, 'isBatchTracked': batchTracked, //
      'units': units ?? [{'unitId': '$id-u', 'unitName': 'حبة', 'conversionFactorToBase': 1.0, 'isBaseUnit': true, 'barcodes': [barcode ?? '100$id']}],
      'batches': batches, 'promotions': promotions,
    };

Map<String, dynamic> promotion(String id, num quantity, num price, {num? max, String start = '2026-01-01T00:00:00', String end = '2030-01-01T00:00:00', String created = '2026-01-01T00:00:00'}) =>
    {'promotionId': id, 'title': 'عرض $id', 'bundleQuantity': quantity, 'bundlePrice': price, 'maxQuantityPerInvoice': max, 'startAtUtc': start, 'endAtUtc': end, 'createdAtUtc': created};

/// سيرفر وهمي بالذاكرة: بيعدّ البيعات بالمفتاح، وبنقدر نقطعه أو نخليه يرفض.
class FakeServer {
  bool offline = false, dropReplies = false;
  Duration delay = Duration.zero;
  int version = 1;
  DateTime utcNow = DateTime.utc(2026, 12, 25, 10);
  List<dynamic> products = [product('1', 'لبن', 1.255), product('2', 'جبنة بيضا', 2.4)];
  final sales = <String, Map<String, dynamic>>{};
  final bodies = <String, List<dynamic>>{};
  final rejectSales = <String>{};
  int salePosts = 0, refreshes = 0;
  bool expireToken = false, rejectRefresh = false;
  void Function(http.Request r)? onRequest;
  final extra = <String, http.Response Function(http.Request r)>{};

  http.Client get client => MockClient((r) async {
        onRequest?.call(r);
        if (offline) throw http.ClientException('no network');
        if (delay > Duration.zero) await Future<void>.delayed(delay);
        final response = _handle(r);
        if (dropReplies) throw http.ClientException('reply lost');
        return response;
      });

  http.Response _handle(http.Request r) {
    final p = r.url.path.replaceFirst('/api/v1', '');
    if (r.method == 'POST' && r.body.isNotEmpty) (bodies[p] ??= []).add(jsonDecode(r.body));
    if (p == '/auth/refresh') {
      refreshes++;
      if (rejectRefresh) return reply({'detail': 'انلغت'}, 401);
      expireToken = false;
      return reply({'accessToken': 'new$refreshes', 'refreshToken': 'r$refreshes'});
    }
    if (expireToken) return reply({'detail': 'x'}, 401);
    for (final e in extra.entries) {
      if (p.startsWith(e.key)) return e.value(r);
    }
    switch (p) {
      case '/system/time-settings':
        return reply({'serverUtcNow': utcNow.toIso8601String()});
      case '/cashier-sync/catalog-version':
        return reply({'version': version});
      case '/cashier-sync/catalog-page':
        final page = int.parse(r.url.queryParameters['pageNumber']!), size = int.parse(r.url.queryParameters['pageSize']!);
        return reply({'items': products.skip((page - 1) * size).take(size).toList(), 'totalCount': products.length});
      case '/payment-methods':
        return reply([{'id': 'cash', 'name': 'Cash'}, {'id': 'visa', 'name': 'Visa'}]);
      case '/sales':
        salePosts++;
        final body = jsonDecode(r.body) as Map<String, dynamic>;
        final id = body['clientRequestId'];
        if (rejectSales.contains(id) || rejectSales.contains('*')) return reply({'detail': 'السيرفر رفض البيعة'}, 422);
        final replay = sales.containsKey(id);
        sales.putIfAbsent(id, () => body);
        return reply({'wasReplay': replay});
    }
    return reply({'detail': 'مش موجود'}, 404);
  }
}

const session = {'accessToken': 't', 'refreshToken': 'r', 'userId': 'u1', 'fullName': 'كاشير تجربة', 'branchId': 'b1'};

void freshDevice({bool signedIn = true, String? server = 'http://localhost:5000/api/v1'}) {
  SharedPreferencesAsyncPlatform.instance = InMemorySharedPreferencesAsync.withData({if (server != null) 'server': server});
  FlutterSecureStorage.setMockInitialValues({if (signedIn) 'session': jsonEncode(session)});
}

Future<ApiClient> signedInClient(http.Client client) async {
  final api = ApiClient(appType: 'Cashier', clientName: 'CashierMobile', httpClient: client);
  await api.restore();
  return api;
}
