import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import '../src/models.dart';
import '../src/receipt.dart';
import 'void_screen.dart';

/// طلبات تطبيق الزبائن: قبول أو رفض، تجهيز، وتسليم بفاتورة. المبلغ والمخزون بيحسبهم السيرفر.
class OrdersScreen extends StatefulWidget {
  final CashierStore store;
  const OrdersScreen({super.key, required this.store});
  @override
  State<OrdersScreen> createState() => _OrdersScreenState();
}

class _OrdersScreenState extends State<OrdersScreen> {
  static const _reasons = ['الأصناف مش متوفرة', 'برّا منطقة التوصيل', 'المحل مسكّر', 'الرقم ما بيرد'];
  Map<String, dynamic>? _order;
  List<dynamic> _drivers = const [];
  final _reference = TextEditingController();

  /// الأصناف اللي حطها بالكيس. على الشاشة بس.
  final _packed = <int>{};
  String? _method;
  bool _busy = false;
  (String, BannerKind)? _message;

  CashierStore get _store => widget.store;

  @override
  void dispose() {
    _reference.dispose();
    super.dispose();
  }

  Future<void> _run(Future<void> Function() work) async {
    if (_busy || !mounted) return;
    setState(() {
      _busy = true;
      _message = null;
    });
    try {
      await work();
    } catch (e) {
      _message = (errorText(e), BannerKind.error);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _load(String id) async => _order = await _store.api.get('/orders/$id');

  Future<void> _open(String id) => _run(() async {
        _order = null;
        _packed.clear();
        _reference.clear();
        _method = _store.paymentMethods.where((m) => m.isCash).firstOrNull?.id;
        await _load(id);
        if (_order!['status'] == 2) _drivers = await _store.api.get('/orders/drivers');
      });

  Future<void> _accept() => _run(() async {
        final id = _order!['id'];
        try {
          await _store.api.post('/orders/$id/accept', null);
        } on ApiException catch (e) {
          if (e.status == 409) await _refresh(id); // كاشير تاني سبقه: بنعرض حالته هلق
          rethrow;
        }
        await _refresh(id);
        _message = ('انقبل الطلب. جهّز الأصناف.', BannerKind.success);
      });

  Future<void> _refresh(String id) async {
    await _load(id);
    await _store.refreshOrders();
    if (_order!['status'] == 2) _drivers = await _store.api.get('/orders/drivers');
  }

  void _close(String text) {
    _order = null;
    _message = (text, BannerKind.success);
  }

  Future<void> _reject() async {
    final reason = await _askReason();
    if (reason == null || !mounted) return;
    await _run(() async {
      await _store.api.post('/orders/${_order!['id']}/reject', {'reason': reason});
      _close('انرفض الطلب. الزبون بيشوف السبب بـ«طلباتي».');
      await _store.refreshOrders();
    });
  }

  Future<String?> _askReason() {
    final text = TextEditingController();
    return showDialog<String>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('ليش بدك ترفضه؟'),
        content: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          const Text('الزبون بيشوف السبب بـ«طلباتي» بالتطبيق.', style: TextStyle(color: AppColors.ink2)),
          const SizedBox(height: 12),
          Wrap(spacing: 8, runSpacing: 8, children: [for (final r in _reasons) ActionChip(label: Text(r), onPressed: () => Navigator.pop(context, r))]),
          const SizedBox(height: 12),
          TextField(key: const Key('rejectReason'), controller: text, maxLength: 200, decoration: const InputDecoration(labelText: 'سبب تاني', counterText: '')),
        ]),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context), child: const Text('رجوع')),
          FilledButton(
              key: const Key('confirmReject'),
              onPressed: () {
                if (text.text.trim().isNotEmpty) Navigator.pop(context, text.text.trim());
              },
              child: const Text('ارفض الطلب')),
        ],
      ),
    );
  }

  Future<void> _assign(String driverId) => _run(() async {
        final id = _order!['id'];
        await _store.api.post('/orders/$id/assign-driver', {'driverId': driverId});
        await _refresh(id);
        _message = ('الطلب مع السائق. هو بيقبض وبيسلّم من صفحته.', BannerKind.success);
      });

  static Dec _due(Map<String, dynamic> order, [String discount = 'couponDiscount']) => (Dec.json(order['estimatedTotal']) - Dec.json(order[discount])).round(3);

  Future<void> _deliver() async {
    final shown = _due(_order!), method = _store.paymentMethods.where((m) => m.id == _method).firstOrNull;
    if (method == null) return setState(() => _message = ('اختار كيف دفع الزبون.', BannerKind.error));
    if (!await askYesNo(context,
        title: 'تسلّم الطلب؟', body: 'قبضت ${shown.money} د.أ ${method.title}؟\nهلق بتطلع الفاتورة وبينقص المخزون.', yes: 'نعم، انسلّم', yesKey: const Key('confirmDeliver'))) {
      return;
    }
    await _run(() async {
      final id = _order!['id'];
      await _load(id);
      final due = _due(_order!);
      // السعر تغيّر وهو عم يجهّز: ما بنقبض غير اللي شافه.
      if (due != shown) throw ApiException(0, 'المبلغ تغيّر من ${shown.money} لـ${due.money} د.أ. تأكد من الزبون وكبس مرة تانية.');
      final reference = _reference.text.trim(), order = _order!;
      final r = await _store.api.post('/orders/$id/complete', {
        'payments': [if (due.isPositive) {'paymentMethodId': method.id, 'amount': due.toJson(), 'externalReference': reference.isEmpty ? null : reference}],
        'clientRequestId': id,
      });
      _close('انسلّم الطلب بفاتورة ${r['invoiceNumber']}: ${Dec.json(r['totalAmount']).money} د.أ ${method.title}.');
      final failure = await _store.printer.print(_receipt(order, r, method), openDrawer: method.isCash && due.isPositive);
      if (failure != null) _message = ('${_message!.$1}\n$failure', BannerKind.warning);
      await _store.refreshOrders();
    });
  }

  Receipt _receipt(Map<String, dynamic> order, dynamic sale, PaymentMethod method) => Receipt.order(
        number: sale['invoiceNumber'],
        cashier: _store.api.session?.fullName ?? '',
        payment: method.title,
        at: _store.now(),
        shop: _store.shopName,
        customer: order['customerName'],
        total: Dec.json(sale['totalAmount']),
        items: [for (final i in order['items']) ('${i['productName']}', Dec.json(i['quantity']), '${i['unitName']}', Dec.json(i['estimatedUnitPrice']))],
      );

  @override
  Widget build(BuildContext context) => TwoPane(
        showDetails: _order != null,
        list: [
          if (_busy) const LinearProgressIndicator(),
          if (_message != null && _order == null) MessageBanner(_message!.$1, kind: _message!.$2),
          if (_store.orders.isEmpty)
            const Padding(
                padding: EdgeInsets.only(top: 40), child: EmptyState(icon: Icons.shopping_bag_outlined, title: 'ما في طلبات', message: 'طلب جديد من تطبيق الزبائن بيبين هون لحاله مع صوت.'))
          else
            for (final o in _store.orders) _tile(o),
        ],
        details: _order == null ? const [EmptyState(icon: Icons.touch_app_outlined, title: 'اختار طلب')] : _details(_order!),
        onBack: () => setState(() => _order = null),
      );

  String _age(String createdAtUtc) {
    final minutes = _store.now().difference(parseUtc(createdAtUtc)).inMinutes;
    return minutes < 1 ? 'هلق' : (minutes < 60 ? 'قبل $minutes دقيقة' : 'قبل ${minutes ~/ 60} ساعة');
  }

  Widget _tile(dynamic o) {
    final waiting = o['status'] == 1;
    return Card(
      clipBehavior: Clip.antiAlias,
      color: _order?['id'] == o['id'] ? AppColors.accentSoft : AppColors.surface,
      child: InkWell(
        key: Key('order-${o['id']}'),
        onTap: _busy ? null : () => _open(o['id']),
        child: Padding(
          padding: const EdgeInsets.all(12),
          child: Row(children: [
            IconTile(waiting ? Icons.notifications_active_outlined : Icons.inventory_2_outlined, tone: waiting ? Tone.red : Tone.amber),
            const SizedBox(width: 12),
            Expanded(
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text('${o['customerName']}', maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
                Text('${o['itemCount']} صنف · ${_age(o['createdAtUtc'])}${o['driverName'] == null ? '' : ' · مع ${o['driverName']}'}', style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
              ]),
            ),
            const SizedBox(width: 8),
            Column(crossAxisAlignment: CrossAxisAlignment.end, children: [
              Text(_due(o, 'estimatedCouponDiscount').money, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700)),
              const SizedBox(height: 4),
              Pill(waiting ? 'بيستنى' : 'قيد التجهيز', tone: waiting ? Tone.red : Tone.amber),
            ]),
          ]),
        ),
      ),
    );
  }

  List<Widget> _details(Map<String, dynamic> order) {
    final status = order['status'], items = order['items'] as List, note = '${order['deliveryNote'] ?? ''}'.trim(), discount = Dec.json(order['couponDiscount']);
    final driver = _store.orders.where((o) => o['id'] == order['id']).firstOrNull?['driverName'];
    final phone = order['customerPhone'], lat = order['deliveryLatitude'], lng = order['deliveryLongitude'];
    return [
      HeroCard(
        label: '${order['customerName']}',
        value: _due(order).money,
        unit: 'د.أ',
        footer: HeroFacts([('صنف', '${items.length}'), ('وصل', _age(order['createdAtUtc'])), if (discount.isPositive) ('كوبون', '-${discount.money}')]),
      ),
      Panel(
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          if (phone != null) _copyRow(Icons.phone_outlined, '$phone'),
          if (note.isNotEmpty) Padding(padding: const EdgeInsets.symmetric(vertical: 6), child: Text('📝 $note')),
          if (lat != null && lng != null) _copyRow(Icons.place_outlined, 'https://maps.google.com/?q=$lat,$lng', label: 'موقع التوصيل (انسخ الرابط)'),
          if (note.isEmpty && lat == null) const Text('بلا عنوان ولا ملاحظة. اتصل بالزبون.', style: TextStyle(color: AppColors.ink2)),
        ]),
      ),
      SectionTitle('الأصناف', trailing: status == 2 ? Text('${_packed.length} / ${items.length}', textDirection: TextDirection.ltr) : null),
      Panel(
        padding: EdgeInsets.zero,
        child: Column(children: [
          for (final (n, i) in items.indexed) ...[
            if (n > 0) const Divider(height: 1),
            if (status == 2)
              CheckboxListTile(key: Key('pack-$n'), value: _packed.contains(n), onChanged: (v) => setState(() => v! ? _packed.add(n) : _packed.remove(n)), title: _name(i), subtitle: _quantity(i))
            else
              ListTile(title: _name(i), subtitle: _quantity(i)),
          ],
        ]),
      ),
      // جنب الأزرار، مش فوق: القائمة طويلة، ورسالة فوقها ما حدا بيشوفها.
      if (_message != null && status == 1) MessageBanner(_message!.$1, kind: _message!.$2),
      if (status == 1)
        FilledButton.icon(key: const Key('acceptOrder'), onPressed: _busy ? null : _accept, icon: const Icon(Icons.check), label: const Text('اقبل الطلب'))
      else if (status == 2) ...[
        if (driver != null)
          MessageBanner('الطلب مع $driver، وهو بيقبض وبيسلّم من صفحته. سلّمه من هون بس إذا رجّعلك المصاري.', kind: BannerKind.warning)
        else if (_drivers.isNotEmpty)
          Row(children: [
            const Text('مع سائق:'),
            const SizedBox(width: 10),
            Expanded(child: Wrap(spacing: 8, runSpacing: 8, children: [for (final d in _drivers) ActionChip(label: Text('${d['fullName']}'), onPressed: _busy ? null : () => _assign(d['id']))])),
          ]),
        const SectionTitle('الزبون دفع'),
        Wrap(spacing: 8, runSpacing: 8, children: [
          for (final m in _store.paymentMethods) ChoicePill(m.title, key: Key('pay-${m.id}'), selected: _method == m.id, onTap: () => setState(() => _method = m.id)),
        ]),
        if (!(_store.paymentMethods.where((m) => m.id == _method).firstOrNull?.isCash ?? true))
          TextField(controller: _reference, textDirection: TextDirection.ltr, maxLength: 200, decoration: const InputDecoration(labelText: 'رقم العملية (اختياري)', counterText: '', prefixIcon: Icon(Icons.tag))),
        if (_packed.length < items.length) const Text('علّم على كل صنف بتحطه بالكيس، عشان ما تنسى إشي.', style: TextStyle(fontSize: 13, color: AppColors.ink2)),
        if (_message != null) MessageBanner(_message!.$1, kind: _message!.$2),
        FilledButton.icon(key: const Key('deliverOrder'), onPressed: _busy ? null : _deliver, icon: const Icon(Icons.shopping_bag_outlined), label: Text('سلّمه واقبض ${_due(order).money}')),
      ] else
        MessageBanner(status == 3 ? 'الطلب انسلّم.' : 'الطلب مرفوض: ${order['rejectionReason'] ?? ''}', kind: BannerKind.warning),
      if (status == 1 || status == 2)
        OutlinedButton.icon(
            key: const Key('rejectOrder'),
            style: OutlinedButton.styleFrom(foregroundColor: AppColors.red),
            onPressed: _busy ? null : _reject,
            icon: const Icon(Icons.close),
            label: Text(status == 1 ? 'ارفضه' : 'الغِ الطلب')),
    ];
  }

  static Widget _name(dynamic i) => Text('${i['productName']}', style: const TextStyle(fontWeight: FontWeight.w700));
  static Widget _quantity(dynamic i) => Text('${Dec.json(i['quantity'])} ${i['unitName']}', style: const TextStyle(fontSize: 15));

  Widget _copyRow(IconData icon, String text, {String? label}) => Row(children: [
        Icon(icon, size: 20, color: AppColors.ink2),
        const SizedBox(width: 10),
        Expanded(child: label != null ? Text(label) : Align(alignment: AlignmentDirectional.centerStart, child: SelectableText(text, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w700)))),
        IconButton(
            tooltip: 'انسخ',
            icon: const Icon(Icons.copy, size: 19),
            onPressed: () {
              Clipboard.setData(ClipboardData(text: text));
              ScaffoldMessenger.of(context).showSnackBar(const SnackBar(content: Text('انتسخ.'), duration: Duration(seconds: 1)));
            }),
      ]);
}
