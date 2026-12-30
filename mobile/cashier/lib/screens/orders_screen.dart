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
  List<dynamic> _drivers = const [], _shortages = const [];
  final _reference = TextEditingController();

  /// الأصناف اللي حطها بالكيس. على الشاشة بس.
  final _packed = <int>{};
  String? _method;
  bool _busy = false;
  (String, BannerKind)? _message;

  /// نفس المفتاح لحد ما ينجح: إعادة المحاولة ما بتطلّع الفكة مرتين.
  String _dispatchId = newRequestId();

  CashierStore get _store => widget.store;

  @override
  void initState() {
    super.initState();
    _loadShortages();
  }

  Future<void> _loadShortages() async {
    try {
      final rows = await _store.api.get('/orders/driver-shortages', {'branchId': _store.branchId});
      if (mounted) setState(() => _shortages = rows);
    } catch (e) {
      debugPrint('shortages: $e'); // بلا نت: القائمة مش أساسية
    }
  }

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
        _dispatchId = newRequestId();
        await _load(id);
        _useReported();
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

  /// السائق قال كيف الزبون دفع: بنبلّش من كلامه، والكاشير بيقدر يغيّر.
  void _useReported() {
    final method = _delivery(_order!)?['reportedPaymentMethodId'];
    if (_store.paymentMethods.any((m) => m.id == method)) _method = method;
  }

  static Map<String, dynamic>? _delivery(dynamic order) => order['delivery'];

  Future<void> _refresh(String id) async {
    await _load(id);
    _useReported();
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

  Future<void> _dispatch() async {
    final asked = await showDialog<(String?, String?, Dec)>(context: context, builder: (_) => _DispatchDialog(drivers: _drivers));
    if (asked == null || !mounted) return;
    await _run(() async {
      final id = _order!['id'];
      final (driverId, name, change) = asked;
      try {
        await _store.api.post('/orders/$id/dispatch', {'driverId': driverId, 'driverName': name, 'changeFloat': change.toJson(), 'clientRequestId': _dispatchId});
        _dispatchId = newRequestId();
      } on ApiException catch (e) {
        if (e.status == 409) await _refresh(id);
        rethrow;
      }
      await _refresh(id);
      _message = (change.isPositive ? 'طلع الطلب. أعطي السائق ${change.money} د.أ فكة من الصندوق.' : 'طلع الطلب مع السائق.', BannerKind.success);
    });
  }

  /// كم سلّم السائق فعلًا. null = تراجع.
  Future<Dec?> _askReceived(String title, Dec expected, String body) =>
      showDialog<Dec>(context: context, builder: (_) => _CashDialog(title: title, body: body, max: expected, yes: 'استلمت', shortNote: (short) => 'ناقص ${short.money} د.أ. بينكتب على السائق وبيوصل للإدارة.'));

  Future<void> _return() async {
    final d = _delivery(_order!)!, change = Dec.json(d['changeFloat']);
    final received = await _askReceived('رجع بلا تسليم؟', change, 'لازم يرجّع الفكة ${change.money} د.أ. الطلب بيضل مفتوح عندك.');
    if (received == null || !mounted) return;
    await _run(() async {
      final id = _order!['id'];
      await _store.api.post('/orders/$id/return-delivery', {'receivedCash': received.toJson()});
      await _refresh(id);
      await _loadShortages();
      _message = ('رجع الطلب للمحل، والفكة للصندوق.', BannerKind.success);
    });
  }

  Future<void> _repay(dynamic s) async {
    final remaining = Dec.json(s['remaining']);
    final amount = await showDialog<Dec>(
        context: context, builder: (_) => _CashDialog(title: 'سداد من ${s['driverName']}', body: 'الباقي عليه ${remaining.money} د.أ من طلب ${s['customerName']}.', max: remaining, yes: 'حطيتهم بالصندوق'));
    if (amount == null || !amount.isPositive || !mounted) return;
    await _run(() async {
      try {
        await _store.api.post('/orders/driver-shortages/${s['deliveryId']}/repay', {'amount': amount.toJson(), 'remaining': remaining.toJson()});
        _message = ('انسجّل ${amount.money} د.أ من ${s['driverName']}.', BannerKind.success);
      } finally {
        await _loadShortages();
      }
    });
  }

  static Dec _due(Map<String, dynamic> order, [String discount = 'couponDiscount']) => (Dec.json(order['estimatedTotal']) - Dec.json(order[discount])).round(3);

  Future<void> _deliver() async {
    final shown = _due(_order!), method = _store.paymentMethods.where((m) => m.id == _method).firstOrNull;
    if (method == null) return setState(() => _message = ('اختار كيف دفع الزبون.', BannerKind.error));
    final delivery = _delivery(_order!);
    Dec? received;
    if (delivery != null) {
      final change = Dec.json(delivery['changeFloat']), expected = change + (method.isCash ? shown : Dec.zero);
      received = await _askReceived('استلمت من ${delivery['driverName']}؟', expected,
          method.isCash ? 'لازم يسلّمك ${expected.money} د.أ: حق الطلب ${shown.money} والفكة ${change.money}.' : 'الزبون دفع ${shown.money} د.أ ${method.title}. لازم يرجّع الفكة بس: ${change.money} د.أ.');
      if (received == null || !mounted) return;
    } else if (!await askYesNo(context,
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
        'receivedCash': received?.toJson(),
      });
      _close('انسلّم الطلب بفاتورة ${r['invoiceNumber']}: ${Dec.json(r['totalAmount']).money} د.أ ${method.title}.');
      final failure = await _store.printer.print(_receipt(order, r, method), openDrawer: received?.isPositive ?? (method.isCash && due.isPositive));
      if (failure != null) _message = ('${_message!.$1}\n$failure', BannerKind.warning);
      await _store.refreshOrders();
      if (delivery != null) await _loadShortages();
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
          if (_shortages.isNotEmpty) ...[
            const SectionTitle('نقص على السائقين'),
            for (final s in _shortages)
              Panel(
                child: Row(children: [
                  Expanded(
                    child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                      Text('${s['driverName']}', maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
                      Text('طلب ${s['customerName']}', maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
                    ]),
                  ),
                  const SizedBox(width: 8),
                  Text(Dec.json(s['remaining']).money, textDirection: TextDirection.ltr, style: const TextStyle(fontWeight: FontWeight.w700, color: AppColors.red)),
                  TextButton(key: Key('repay-${s['deliveryId']}'), onPressed: _busy ? null : () => _repay(s), child: const Text('سدّد')),
                ]),
              ),
          ],
        ],
        details: _order == null ? const [EmptyState(icon: Icons.touch_app_outlined, title: 'اختار طلب')] : _details(_order!),
        onBack: () => setState(() => _order = null),
      );

  String _age(String createdAtUtc) {
    final minutes = _store.now().difference(parseUtc(createdAtUtc)).inMinutes;
    return minutes < 1 ? 'هلق' : (minutes < 60 ? 'قبل $minutes دقيقة' : 'قبل ${minutes ~/ 60} ساعة');
  }

  Widget _tile(dynamic o) {
    final waiting = o['status'] == 1, delivery = _delivery(o);
    return Card(
      clipBehavior: Clip.antiAlias,
      color: _order?['id'] == o['id'] ? AppColors.accentSoft : AppColors.surface,
      child: InkWell(
        key: Key('order-${o['id']}'),
        onTap: _busy ? null : () => _open(o['id']),
        child: Padding(
          padding: const EdgeInsets.all(12),
          child: Row(children: [
            IconTile(waiting ? Icons.notifications_active_outlined : (delivery != null ? Icons.delivery_dining_outlined : Icons.inventory_2_outlined), tone: waiting ? Tone.red : Tone.amber),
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
              Pill(waiting ? 'بيستنى' : (delivery == null ? 'قيد التجهيز' : (delivery['reportedAtUtc'] != null ? 'سلّمه، استلم منه' : 'مع السائق')), tone: waiting ? Tone.red : (delivery?['reportedAtUtc'] != null ? Tone.green : Tone.amber)),
            ]),
          ]),
        ),
      ),
    );
  }

  List<Widget> _details(Map<String, dynamic> order) {
    final status = order['status'], items = order['items'] as List, note = '${order['deliveryNote'] ?? ''}'.trim(), discount = Dec.json(order['couponDiscount']);
    final delivery = _delivery(order), change = delivery == null ? Dec.zero : Dec.json(delivery['changeFloat']);
    final cash = _store.paymentMethods.where((m) => m.id == _method).firstOrNull?.isCash ?? true;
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
      SectionTitle('الأصناف', trailing: status == 2 && delivery == null ? Text('${_packed.length} / ${items.length}', textDirection: TextDirection.ltr) : null),
      Panel(
        padding: EdgeInsets.zero,
        child: Column(children: [
          for (final (n, i) in items.indexed) ...[
            if (n > 0) const Divider(height: 1),
            if (status == 2 && delivery == null)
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
        if (delivery != null)
          MessageBanner(
              '${delivery['reportedAtUtc'] != null ? 'السائق ${delivery['driverName']} سلّم الطلب، وضل يسلّمك المصاري.' : 'الطلب مع ${delivery['driverName']}، طلع ${_age(delivery['dispatchedAtUtc'])}.'} أخد فكة ${change.money} د.أ.',
              kind: BannerKind.warning)
        else
          OutlinedButton.icon(key: const Key('dispatchOrder'), onPressed: _busy ? null : _dispatch, icon: const Icon(Icons.delivery_dining_outlined), label: const Text('طلع مع السائق')),
        const SectionTitle('الزبون دفع'),
        Wrap(spacing: 8, runSpacing: 8, children: [
          for (final m in _store.paymentMethods) ChoicePill(m.title, key: Key('pay-${m.id}'), selected: _method == m.id, onTap: () => setState(() => _method = m.id)),
        ]),
        if (!cash)
          TextField(controller: _reference, textDirection: TextDirection.ltr, maxLength: 200, decoration: const InputDecoration(labelText: 'رقم العملية (اختياري)', counterText: '', prefixIcon: Icon(Icons.tag))),
        if (delivery == null && _packed.length < items.length) const Text('علّم على كل صنف بتحطه بالكيس، عشان ما تنسى إشي.', style: TextStyle(fontSize: 13, color: AppColors.ink2)),
        if (_message != null) MessageBanner(_message!.$1, kind: _message!.$2),
        FilledButton.icon(key: const Key('deliverOrder'), onPressed: _busy ? null : _deliver, icon: const Icon(Icons.shopping_bag_outlined), label: Text(delivery == null ? 'سلّمه واقبض ${_due(order).money}' : 'استلمت من السائق ${(change + (cash ? _due(order) : Dec.zero)).money}')),
        if (delivery != null)
          OutlinedButton.icon(key: const Key('returnDelivery'), onPressed: _busy ? null : _return, icon: const Icon(Icons.undo), label: const Text('رجع بلا تسليم')),
      ] else
        MessageBanner(status == 3 ? 'الطلب انسلّم.' : 'الطلب مرفوض: ${order['rejectionReason'] ?? ''}', kind: BannerKind.warning),
      if (status == 1 || (status == 2 && delivery == null))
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

class _DispatchDialog extends StatefulWidget {
  final List<dynamic> drivers;
  const _DispatchDialog({required this.drivers});
  @override
  State<_DispatchDialog> createState() => _DispatchDialogState();
}

class _DispatchDialogState extends State<_DispatchDialog> {
  final _name = TextEditingController(), _change = TextEditingController();
  String? _driver, _error;

  @override
  void dispose() {
    _name.dispose();
    _change.dispose();
    super.dispose();
  }

  void _submit() {
    final name = _name.text.trim(), change = _change.text.trim().isEmpty ? Dec.zero : Dec.tryParseInput(_change.text);
    if (_driver == null && name.isEmpty) return setState(() => _error = 'اختار السائق أو اكتب اسمه.');
    if (change == null || change.isNegative) return setState(() => _error = 'مبلغ الفكة مش رقم صحيح.');
    Navigator.pop(context, (_driver, _driver == null ? name : null, change));
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
        scrollable: true,
        title: const Text('مين أخد الطلب؟'),
        content: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Wrap(spacing: 8, runSpacing: 8, children: [
            for (final d in widget.drivers)
              ChoicePill('${d['fullName']}', key: Key('driver-${d['id']}'), selected: _driver == d['id'], onTap: () => setState(() {
                    _driver = _driver == d['id'] ? null : d['id'];
                    _name.clear();
                  })),
          ]),
          const SizedBox(height: 12),
          TextField(
              key: const Key('driverName'),
              controller: _name,
              maxLength: 100,
              onChanged: (_) => setState(() => _driver = null),
              decoration: const InputDecoration(labelText: 'سائق من برّا: اسمه', counterText: '')),
          const SizedBox(height: 12),
          TextField(
              key: const Key('changeFloat'),
              controller: _change,
              keyboardType: const TextInputType.numberWithOptions(decimal: true),
              textDirection: TextDirection.ltr,
              decoration: const InputDecoration(labelText: 'كم أخد فكة من الصندوق؟', hintText: '0')),
          if (_error != null) ...[const SizedBox(height: 10), Text(_error!, style: const TextStyle(color: AppColors.red))],
        ]),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context), child: const Text('رجوع')),
          FilledButton(key: const Key('confirmDispatch'), onPressed: _submit, child: const Text('طلع الطلب')),
        ],
      );
}

/// مبلغ كاش، من صفر لحد [max]. بيرجع بالمبلغ أو null.
class _CashDialog extends StatefulWidget {
  final String title, body, yes;
  final Dec max;
  final String Function(Dec short)? shortNote;
  const _CashDialog({required this.title, required this.body, required this.max, required this.yes, this.shortNote});
  @override
  State<_CashDialog> createState() => _CashDialogState();
}

class _CashDialogState extends State<_CashDialog> {
  late final _amount = TextEditingController(text: widget.max.money.replaceAll(',', '')); // الفاصلة بالخانة عشرية، فـ"1,234.500" ما كانت تنقرا

  @override
  void dispose() {
    _amount.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final value = Dec.tryParseInput(_amount.text), valid = value != null && !value.isNegative && !(widget.max - value).isNegative;
    final short = valid ? widget.max - value : Dec.zero;
    return AlertDialog(
      scrollable: true,
      title: Text(widget.title),
      content: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Text(widget.body),
        const SizedBox(height: 12),
        TextField(
            key: const Key('receivedCash'),
            controller: _amount,
            onChanged: (_) => setState(() {}),
            keyboardType: const TextInputType.numberWithOptions(decimal: true),
            textDirection: TextDirection.ltr,
            decoration: InputDecoration(labelText: 'كم استلمت كاش؟', errorText: valid ? null : 'من 0 لـ${widget.max.money}')),
        if (short.isPositive && widget.shortNote != null) ...[const SizedBox(height: 10), Text(widget.shortNote!(short), style: const TextStyle(color: AppColors.red))],
      ]),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('رجوع')),
        FilledButton(key: const Key('confirmCash'), onPressed: valid ? () => Navigator.pop(context, value) : null, child: Text(widget.yes)),
      ],
    );
  }
}
