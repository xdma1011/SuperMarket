import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import '../src/models.dart';
import 'void_screen.dart';

/// كبس كاش والزبون دفع كليك (أو العكس). قبل التقفيل بس ولفواتيره هو، والسيرفر هو اللي بيقرر. من كاش لغيره بدها رقم العملية.
class PaymentChangeScreen extends StatefulWidget {
  final CashierStore store;
  const PaymentChangeScreen({super.key, required this.store});
  @override
  State<PaymentChangeScreen> createState() => _PaymentChangeScreenState();
}

class _PaymentChangeScreenState extends State<PaymentChangeScreen> {
  final _search = TextEditingController(), _reference = TextEditingController();
  List<dynamic>? _found;
  Map<String, dynamic>? _invoice;
  String? _payment, _to;

  /// ثابت لنفس المحاولة: رد ضاع بالنت وكبس مرة تانية = نقل واحد.
  String _requestId = newRequestId();
  bool _busy = false;
  (String, BannerKind)? _message;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addPostFrameCallback((_) => _find());
  }

  @override
  void dispose() {
    _search.dispose();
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

  Future<void> _load() async {
    final text = _search.text.trim();
    final r = await widget.store.api.get('/sales', {
      'pageNumber': 1, 'pageSize': 20, 'sortDirection': 'desc', 'branchId': widget.store.branchId, //
      if (text.isEmpty) 'cashierUserId': widget.store.api.session!.userId else 'search': text,
    });
    _found = r['items'];
  }

  Future<void> _find() => _run(() async {
        _invoice = null;
        await _load();
      });

  Future<void> _open(String id) => _run(() async {
        _invoice = null;
        final invoice = await widget.store.api.get('/sales/$id');
        final payments = invoice['payments'] as List? ?? const [];
        _invoice = invoice;
        _pick(payments.length == 1 ? payments.single['id'] : null, null);
      });

  void _pick(String? payment, String? to) {
    _payment = payment;
    _to = to;
    _requestId = newRequestId();
  }

  PaymentMethod _method(Map<String, dynamic> p) => PaymentMethod(p['paymentMethodId'], p['paymentMethodName']);
  Map<String, dynamic>? get _from => (_invoice?['payments'] as List?)?.where((p) => p['id'] == _payment).firstOrNull;
  bool get _needsReference => _from != null && _method(_from!).isCash && _to != null;

  Future<void> _submit() async {
    final from = _from, to = widget.store.paymentMethods.where((m) => m.id == _to).firstOrNull;
    if (_busy || from == null || to == null) return;
    final reference = _reference.text.trim();
    if (_needsReference && reference.isEmpty) return setState(() => _message = ('اكتب رقم عملية الـ${to.title}. الإدارة بتطابقها مع البنك.', BannerKind.error));
    await _run(() async {
      final r = await widget.store.api.post('/sales/${_invoice!['id']}/payments/${from['id']}/change-method',
          {'paymentMethodId': to.id, 'externalReference': reference.isEmpty ? null : reference, 'clientRequestId': _requestId});
      _invoice = null;
      _reference.clear();
      _pick(null, null);
      final done = ('الفاتورة ${r['invoiceNumber']}: ${Dec.json(r['amount']).money} د.أ صارت ${r['toMethod']} بدل ${r['fromMethod']}.', BannerKind.success);
      _message = done;
      try {
        await _load();
      } on ApiException catch (e) {
        debugPrint('reload: $e'); // النقل صار، والقائمة بس ما تحدّثت
      }
    });
  }

  @override
  Widget build(BuildContext context) => TwoPane(
        showDetails: _invoice != null,
        list: [
          TextField(
              key: const Key('changeSearch'),
              controller: _search,
              onSubmitted: (_) => _find(),
              textInputAction: TextInputAction.search,
              decoration: InputDecoration(
                  hintText: 'رقم الفاتورة (فاضي = آخر فواتيرك)',
                  prefixIcon: const Icon(Icons.receipt_long_outlined),
                  suffixIcon: IconButton(tooltip: 'ابحث', onPressed: _busy ? null : _find, icon: const Icon(Icons.search)))),
          if (_busy) const LinearProgressIndicator(),
          if (_message != null && _invoice == null) MessageBanner(_message!.$1, kind: _message!.$2),
          if (_found != null && _found!.isEmpty)
            const EmptyState(icon: Icons.search_off, title: 'ما في فواتير', message: 'بيعة لسا ما وصلت للسيرفر ما بتبين هون.')
          else
            for (final s in _found ?? const []) InvoiceTile(s, selected: _invoice?['id'] == s['id'], onTap: _busy ? null : () => _open(s['id'])),
        ],
        details: _invoice == null
            ? const [EmptyState(icon: Icons.swap_horiz, title: 'اختار الفاتورة', message: 'انكبست كاش والزبون دفع كليك، أو العكس؟ صلّحها قبل التقفيل.')]
            : _details(_invoice!),
        onBack: () => setState(() => _invoice = null),
      );

  List<Widget> _details(Map<String, dynamic> invoice) {
    final payments = (invoice['payments'] as List? ?? const []).cast<Map<String, dynamic>>(), from = _from;
    return [
      InvoiceSummary(invoice),
      if (payments.isEmpty) const MessageBanner('ما في دفعة على هالفاتورة.', kind: BannerKind.warning),
      if (payments.isNotEmpty) const SectionTitle('الدفعة'),
      Wrap(spacing: 8, runSpacing: 8, children: [
        for (final p in payments)
          ChoicePill('${_method(p).title} · ${Dec.json(p['amount']).money}', key: Key('payment-${p['id']}'), selected: _payment == p['id'], onTap: () => setState(() => _pick(p['id'], null))),
      ]),
      if (from != null) ...[
        const SectionTitle('الصح إنها'),
        Wrap(spacing: 8, runSpacing: 8, children: [
          for (final m in widget.store.paymentMethods.where((m) => m.id != from['paymentMethodId']))
            ChoicePill(m.title, key: Key('to-${m.id}'), selected: _to == m.id, onTap: () => setState(() => _pick(_payment, m.id))),
        ]),
      ],
      if (_to != null) ...[
        if (!(widget.store.paymentMethods.where((m) => m.id == _to).firstOrNull?.isCash ?? true))
          TextField(
              key: const Key('changeReference'),
              controller: _reference,
              textDirection: TextDirection.ltr,
              maxLength: 200,
              decoration: InputDecoration(labelText: _needsReference ? 'رقم العملية (لازم)' : 'رقم العملية (اختياري)', counterText: '', prefixIcon: const Icon(Icons.tag))),
        if (_needsReference) const Text('بيوصل تنبيه للإدارة وبتطابق الرقم مع البنك.', style: TextStyle(fontSize: 13, color: AppColors.ink2)),
        FilledButton.icon(key: const Key('submitChange'), onPressed: _busy ? null : _submit, icon: const Icon(Icons.swap_horiz), label: const Text('غيّر طريقة الدفع')),
      ],
      if (_message != null) MessageBanner(_message!.$1, kind: _message!.$2),
    ];
  }
}
