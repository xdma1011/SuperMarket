import 'package:spkt_core/spkt_core.dart';

DateTime parseUtc(String s) => DateTime.parse(s.endsWith('Z') || s.contains('+') ? s : '${s}Z').toUtc();

class Promotion {
  final String id, title;
  final Dec bundleQuantity, bundlePrice;
  final Dec? maxQuantity;
  final DateTime start, end, created;
  Promotion.fromJson(Map<String, dynamic> j)
      : id = j['promotionId'],
        title = j['title'] ?? '',
        bundleQuantity = Dec.json(j['bundleQuantity']),
        bundlePrice = Dec.json(j['bundlePrice']),
        maxQuantity = j['maxQuantityPerInvoice'] == null ? null : Dec.json(j['maxQuantityPerInvoice']),
        start = parseUtc(j['startAtUtc']),
        end = parseUtc(j['endAtUtc']),
        created = parseUtc(j['createdAtUtc']);

  Map<String, dynamic> toJson() => {
        'promotionId': id, 'title': title, 'bundleQuantity': '$bundleQuantity', 'bundlePrice': '$bundlePrice', 'maxQuantityPerInvoice': maxQuantity?.toString(), //
        'startAtUtc': start.toIso8601String(), 'endAtUtc': end.toIso8601String(), 'createdAtUtc': created.toIso8601String(),
      };

  bool activeAt(DateTime now) => !start.isAfter(now) && !end.isBefore(now);

  /// نسخة حرفية من PromotionPricingCalculator بالسيرفر: الكمية والسعر بالوحدة الأساسية.
  Dec amountFor(Dec quantity, Dec unitPrice) {
    if (!bundleQuantity.isPositive || !quantity.isPositive) return Dec.zero;
    final eligible = maxQuantity == null ? quantity : quantity.min(maxQuantity!);
    final bundles = eligible.floorDiv(bundleQuantity);
    if (!bundles.isPositive) return Dec.zero;
    final saved = bundles * bundleQuantity * unitPrice - bundles * bundlePrice;
    return saved.isPositive ? saved : Dec.zero;
  }
}

class ProductUnit {
  final String id, name;
  final Dec factor;
  final bool isBase;
  final List<String> barcodes;
  ProductUnit.fromJson(Map<String, dynamic> j)
      : id = j['unitId'],
        name = j['unitName'],
        factor = Dec.json(j['conversionFactorToBase']),
        isBase = j['isBaseUnit'] == true,
        barcodes = [...?j['barcodes']];

  Map<String, dynamic> toJson() => {'unitId': id, 'unitName': name, 'conversionFactorToBase': '$factor', 'isBaseUnit': isBase, 'barcodes': barcodes};
}

class Batch {
  final String id, number;
  final String? expiry;
  final Dec available;
  Batch.fromJson(Map<String, dynamic> j)
      : id = j['batchId'],
        number = j['batchNumber'] ?? '',
        expiry = j['expiryDate'],
        available = Dec.json(j['quantityAvailable']);

  Map<String, dynamic> toJson() => {'batchId': id, 'batchNumber': number, 'expiryDate': expiry, 'quantityAvailable': '$available'};
}

class Product {
  final String id, name, category;
  final Dec price;
  final bool available, batchTracked;
  final List<ProductUnit> units;
  final List<Batch> batches;
  final List<Promotion> promotions;
  Product.fromJson(Map<String, dynamic> j)
      : id = j['productId'],
        name = j['name'],
        category = j['categoryName'] ?? '',
        price = Dec.json(j['sellingPrice']),
        available = j['isAvailableForSale'] == true,
        batchTracked = j['isBatchTracked'] == true,
        units = [for (final u in j['units'] ?? const []) ProductUnit.fromJson(u)]..sort((a, b) => a.factor.compareTo(b.factor)),
        batches = [for (final b in j['batches'] ?? const []) Batch.fromJson(b)]
          ..sort((a, b) => (a.expiry ?? '9999').compareTo(b.expiry ?? '9999')),
        promotions = [for (final p in j['promotions'] ?? const []) Promotion.fromJson(p)]..sort((a, b) => a.created.compareTo(b.created));

  Promotion? promotionAt(DateTime now) => promotions.where((p) => p.activeAt(now)).firstOrNull;
}

/// تخزين مضغوط للأصناف: قوائم بلا أسماء حقول. تخزين المتصفح ~5 مليون حرف، ولازم يضل مكان للبيعات المعلّقة.
const _unitKeys = ['unitId', 'unitName', 'conversionFactorToBase', 'isBaseUnit', 'barcodes'];
const _batchKeys = ['batchId', 'batchNumber', 'expiryDate', 'quantityAvailable'];
const _promotionKeys = ['promotionId', 'title', 'bundleQuantity', 'bundlePrice', 'maxQuantityPerInvoice', 'startAtUtc', 'endAtUtc', 'createdAtUtc'];
const _productKeys = ['productId', 'name', 'sellingPrice', 'isAvailableForSale', 'isBatchTracked'];
const _lists = {'units': _unitKeys, 'batches': _batchKeys, 'promotions': _promotionKeys};

List<dynamic> packProduct(Map<String, dynamic> j) => [
      for (final k in _productKeys) j[k],
      for (final e in _lists.entries) [for (final row in j[e.key] ?? const []) [for (final k in e.value) row[k]]],
      j['categoryName'], // بالآخر: كتالوج محفوظ من نسخة أقدم بلاه بينقرأ عادي
    ];

Map<String, dynamic> unpackProduct(List<dynamic> row) => {
      for (final (i, k) in _productKeys.indexed) k: row[i],
      for (final (n, e) in _lists.entries.indexed)
        e.key: [for (final r in row[_productKeys.length + n]) {for (final (i, k) in e.value.indexed) k: r[i]}],
      if (row.length > _productKeys.length + _lists.length) 'categoryName': row.last,
    };

class PaymentMethod {
  final String id, name;
  PaymentMethod(this.id, this.name);
  PaymentMethod.fromJson(Map<String, dynamic> j) : this(j['id'], j['name']);
  Map<String, dynamic> toJson() => {'id': id, 'name': name};
  String get title => switch (name.toLowerCase()) { 'cash' => 'كاش', 'visa' => 'فيزا', 'cliq' || 'click' => 'كليك', _ => name };
  bool get isCash => title == 'كاش';
}

class CartLine {
  final Product product;
  final ProductUnit unit;
  final Batch? batch;
  final Promotion? promotion;
  final int catalogVersion;

  /// سعر الوحدة الأساسية لحظة الإضافة (مع catalogVersion): المزامنة ممكن تغيّر السعر وإحنا بنص السلة.
  final Dec basePrice;
  Dec quantity;
  CartLine({required this.product, required this.unit, required this.quantity, required this.catalogVersion, this.batch, this.promotion})
      : basePrice = product.price;

  /// سطر من فاتورة معلّقة: بيرجع بسعره ونسخة كتالوجه لحظة ما انضاف، مش بأسعار اليوم.
  CartLine.held(Map<String, dynamic> j)
      : this(
          product: Product.fromJson({
            'productId': j['productId'], 'name': j['name'], 'sellingPrice': j['basePrice'], 'isAvailableForSale': true, 'isBatchTracked': j['batch'] != null, //
          }),
          unit: ProductUnit.fromJson(j['unit']),
          quantity: Dec.parse(j['quantity']),
          catalogVersion: j['catalogVersion'],
          batch: j['batch'] == null ? null : Batch.fromJson(j['batch']),
          promotion: j['promotion'] == null ? null : Promotion.fromJson(j['promotion']),
        );

  Map<String, dynamic> toHeld() => {
        'productId': product.id, 'name': product.name, 'basePrice': '$basePrice', 'unit': unit, 'quantity': '$quantity', //
        'catalogVersion': catalogVersion, 'batch': batch, 'promotion': promotion,
      };

  Dec get unitPrice => basePrice * unit.factor;
  Dec get promotionAmount => promotion?.amountFor(quantity * unit.factor, basePrice) ?? Dec.zero;

  /// نفس SaleInvoiceItem.LineTotalOf بالسيرفر.
  Dec get total => (quantity * unitPrice - promotionAmount).round(3);
  bool get overStock => batch != null && quantity * unit.factor > batch!.available;

  Map<String, dynamic> toJson() => {
        'productId': product.id,
        'productUnitId': unit.id,
        'quantity': quantity.toJson(),
        'manualDiscountAmount': 0,
        'productBatchId': batch?.id,
        'catalogVersion': catalogVersion,
        // العرض اللي انطبق فعلًا بس: السيرفر بيحترم قرار الكاشير.
        'promotionId': promotionAmount.isPositive ? promotion!.id : null,
      };
}

/// سلة كاملة: أصناف، ورقم الزبون، والطلب الجاهز اللي نزلت منه (لو فيه).
class HeldCart {
  final String id;
  final DateTime at;
  final List<CartLine> lines;
  final String? customerPhone, orderId, note;

  /// كلمة الكاشير عشان يميّزها ("أبو أحمد، علبة زيت").
  final String? label;

  /// اللي كان فيها لما انعلّقت، وبيضل معها بعد ما ترجع للسلة: لو انحذفت أو انباعت بأقل بتطلع للإدارة بملخّص الوردية.
  final HeldSnapshot? held;
  HeldCart({required this.id, required this.at, required this.lines, this.customerPhone, this.orderId, this.note, this.label, this.held});
  HeldCart withLabel(String? text) => HeldCart(id: id, at: at, lines: lines, customerPhone: customerPhone, orderId: orderId, note: note, label: text, held: held);
  HeldCart.fromJson(Map<String, dynamic> j)
      : this(
          id: j['id'],
          at: DateTime.parse(j['at']),
          lines: [for (final l in j['lines']) CartLine.held(l)],
          customerPhone: j['customerPhone'],
          orderId: j['orderId'],
          note: j['note'],
          label: j['label'],
          held: j['held'] == null ? null : HeldSnapshot.fromJson(j['held']),
        );
  Map<String, dynamic> toJson() =>
      {'id': id, 'at': at.toIso8601String(), 'lines': [for (final l in lines) l.toHeld()], 'customerPhone': customerPhone, 'orderId': orderId, 'note': note, 'label': label, 'held': held?.toJson()};
  Dec get total => sumDec(lines.map((l) => l.total));

  /// تعليق تاني لنفس السلة: بيضل الأكبر، عشان إنقاصها وإعادة تعليقها ما يمحي اللي كان.
  HeldSnapshot get snapshot => held != null && held!.total >= total ? held! : HeldSnapshot.of(this);
}

class HeldSnapshot {
  static const _maxItems = 300;
  final Dec total;
  final String items;
  final DateTime at;
  const HeldSnapshot(this.total, this.items, this.at);
  factory HeldSnapshot.of(HeldCart c) {
    final items = c.lines.map((l) => '${l.product.name} ×${l.quantity}').join('، ');
    return HeldSnapshot(c.total, items.length > _maxItems ? '${items.substring(0, _maxItems)}…' : items, c.at);
  }
  HeldSnapshot.fromJson(Map<String, dynamic> j) : this(Dec.parse(j['total']), j['items'], DateTime.parse(j['at']));
  Map<String, dynamic> toJson() => {'total': '$total', 'items': items, 'at': at.toIso8601String()};
}

class PendingSale {
  final String id, branchId;
  final DateTime soldAt;
  final Dec total, paid;
  final String payload;
  int attempts;
  String? lastError;
  bool rejected;
  PendingSale(
      {required this.id, required this.branchId, required this.soldAt, required this.total, required this.paid, required this.payload, this.attempts = 0, this.lastError, this.rejected = false});

  factory PendingSale.fromJson(Map<String, dynamic> j) => PendingSale(
      id: j['id'],
      branchId: j['branchId'],
      soldAt: DateTime.parse(j['soldAt']),
      total: Dec.parse(j['total']),
      paid: Dec.parse(j['paid']),
      payload: j['payload'],
      attempts: j['attempts'] ?? 0,
      lastError: j['lastError'],
      rejected: j['rejected'] == true);

  Map<String, dynamic> toJson() => {
        'id': id, 'branchId': branchId, 'soldAt': soldAt.toIso8601String(), 'total': '$total', 'paid': '$paid', //
        'payload': payload, 'attempts': attempts, 'lastError': lastError, 'rejected': rejected,
      };
}

/// قيمة إرجاع كمية من سطر: نفس SaleInvoice.ReturnValue بالسيرفر (من صافي السطر بعد الخصومات، بالتراكم).
Dec returnValue({required Dec net, required Dec sold, required Dec returnedBefore, required Dec returning}) {
  Dec at(Dec returned) => returned >= sold ? net : Dec.mulDivRound(net, returned, sold, 3);
  return at(returnedBefore + returning) - at(returnedBefore);
}

/// توزيع المبلغ المرجّع: الطريقة المختارة أول لحد المدفوع فيها، والباقي على غيرها. نفس RefundSplitter بكاشير ويندوز.
List<(String, Dec)> splitRefund(Dec total, String selected, List<(String, Dec)> refundable) {
  if (total.isZero) return const [];
  if (total > sumDec(refundable.map((r) => r.$2)) || refundable.every((r) => r.$1 != selected)) return [(selected, total)];
  final ordered = [...refundable.where((r) => r.$1 == selected), ...refundable.where((r) => r.$1 != selected)];
  final result = <(String, Dec)>[];
  var left = total;
  for (final (id, max) in ordered) {
    final amount = left.min(max);
    if (amount.isPositive) {
      result.add((id, amount));
      left -= amount;
    }
  }
  return result;
}
