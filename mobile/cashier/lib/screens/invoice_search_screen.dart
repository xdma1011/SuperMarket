import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import 'void_screen.dart' show InvoiceSummary, InvoiceTile, TwoPane;

/// فواتير بين وقتين، وفلتر صنف: المحل بيرجع لتسجيل الكاميرا وبدّه يتأكد هل الصنف انضرب. قراءة بس.
class InvoiceSearchScreen extends StatefulWidget {
  final CashierStore store;
  const InvoiceSearchScreen({super.key, required this.store});
  @override
  State<InvoiceSearchScreen> createState() => _InvoiceSearchScreenState();
}

class _InvoiceSearchScreenState extends State<InvoiceSearchScreen> {
  static final _time = RegExp(r'^(\d{1,2})(?:[:.٫](\d{2}))?$');
  static const _limit = 100;
  final _from = TextEditingController(), _to = TextEditingController(), _product = TextEditingController();
  late DateTime _day;
  List<dynamic>? _found;
  int _total = 0;
  String _selected = '';
  Map<String, dynamic>? _invoice;
  bool _busy = false, _loadingInvoice = false;
  String? _error, _none;

  @override
  void initState() {
    super.initState();
    _lastHalfHour();
  }

  @override
  void dispose() {
    _from.dispose();
    _to.dispose();
    _product.dispose();
    super.dispose();
  }

  static String _clock(DateTime t) => t.toString().substring(11, 16);

  /// الحالة الأشيع: الزبون لسا طالع.
  void _lastHalfHour() {
    final now = widget.store.now().toLocal(), start = now.subtract(const Duration(minutes: 30));
    _day = DateTime(now.year, now.month, now.day);
    _from.text = start.day == now.day ? _clock(start) : '00:00';
    _to.text = _clock(now);
  }

  static (int, int)? _parse(String text) {
    final western = text.trim().replaceAllMapped(RegExp('[٠-٩]'), (m) => '${m[0]!.codeUnitAt(0) - 0x660}');
    final m = _time.firstMatch(western);
    if (m == null) return null;
    final h = int.parse(m[1]!), min = int.parse(m[2] ?? '0');
    return h < 24 && min < 60 ? (h, min) : null;
  }

  Future<void> _search() async {
    if (_busy) return;
    final from = _parse(_from.text), to = _parse(_to.text);
    String two(int n) => '$n'.padLeft(2, '0');
    if (from == null || to == null) return setState(() => _error = 'الوقت لازم يكون ساعة:دقيقة، مثلًا 14:25.');
    if (to.$1 * 60 + to.$2 < from.$1 * 60 + from.$2) return setState(() => _error = 'وقت "لـ" قبل وقت "من".');
    // "لـ 14:40" بتشمل الدقيقة كلها.
    final start = DateTime(_day.year, _day.month, _day.day, from.$1, from.$2), end = DateTime(_day.year, _day.month, _day.day, to.$1, to.$2, 59, 999);
    final product = _product.text.trim();
    setState(() {
      _busy = true;
      _error = _none = null;
      _found = null;
      _invoice = null;
      _selected = '';
    });
    try {
      final r = await widget.store.api.get('/sales', {
        'pageNumber': 1, 'pageSize': _limit, 'branchId': widget.store.branchId, //
        'fromUtc': start.toUtc().toIso8601String(), 'toUtc': end.toUtc().toIso8601String(), if (product.isNotEmpty) 'productSearch': product,
      });
      final items = [...r['items'] as List]..sort((a, b) => '${a['createdAtUtc']}'.compareTo('${b['createdAtUtc']}'));
      final window = '\u2066${two(from.$1)}:${two(from.$2)}\u2069 و\u2066${two(to.$1)}:${two(to.$2)}\u2069';
      _found = items;
      _total = r['totalCount'] ?? items.length;
      if (items.isEmpty) _none = product.isEmpty ? 'ما في فواتير بين $window.' : 'ما في ولا فاتورة فيها "$product" بين $window. يعني الصنف ما انضرب بهالوقت.';
    } catch (e) {
      _error = errorText(e);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _open(String id) async {
    setState(() {
      _selected = id;
      _invoice = null;
      _error = null;
      _loadingInvoice = true;
    });
    Map<String, dynamic>? invoice;
    String? error;
    try {
      invoice = await widget.store.api.get('/sales/$id');
    } catch (e) {
      error = errorText(e);
    }
    // الكاشير ممكن يكون نقل لفاتورة تانية وإحنا بنستنى.
    if (!mounted || _selected != id) return;
    setState(() {
      _loadingInvoice = false;
      _invoice = invoice;
      _error = error;
    });
  }

  String get _dayTitle {
    final now = widget.store.now().toLocal(), days = DateTime.utc(now.year, now.month, now.day).difference(DateTime.utc(_day.year, _day.month, _day.day)).inDays;
    final date = '\u2066${_day.toString().substring(0, 10)}\u2069';
    return switch (days) { 0 => 'اليوم · $date', 1 => 'مبارح · $date', _ => '${dayName(_day)} · $date' };
  }

  bool get _isToday {
    final now = widget.store.now().toLocal();
    return !_day.isBefore(DateTime(now.year, now.month, now.day));
  }

  void _moveDay(int by) => setState(() => _day = DateTime(_day.year, _day.month, _day.day + by));

  @override
  Widget build(BuildContext context) => TwoPane(
        showDetails: _invoice != null,
        onBack: () => setState(() {
          _invoice = null;
          _selected = '';
        }),
        list: [
          Panel(
            child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
              Row(children: [
                IconButton(tooltip: 'اليوم اللي قبل', onPressed: () => _moveDay(-1), icon: const Icon(Icons.chevron_left)),
                Expanded(child: Text(_dayTitle, textAlign: TextAlign.center, style: const TextStyle(fontWeight: FontWeight.w700))),
                IconButton(tooltip: 'اليوم اللي بعد', onPressed: _isToday ? null : () => _moveDay(1), icon: const Icon(Icons.chevron_right)),
              ]),
              const SizedBox(height: 10),
              Row(children: [
                Expanded(child: _timeField('fromTime', _from, 'من')),
                const SizedBox(width: 10),
                Expanded(child: _timeField('toTime', _to, 'لـ')),
              ]),
              const SizedBox(height: 10),
              TextField(
                  key: const Key('productFilter'),
                  controller: _product,
                  textInputAction: TextInputAction.search,
                  onSubmitted: (_) => _search(),
                  decoration: const InputDecoration(labelText: 'صنف أو باركود (اختياري)', prefixIcon: Icon(Icons.inventory_2_outlined))),
              const SizedBox(height: 12),
              Row(children: [
                Expanded(child: FilledButton.icon(key: const Key('searchInvoices'), onPressed: _busy ? null : _search, icon: const Icon(Icons.search), label: Text(_busy ? 'جارٍ البحث…' : 'ابحث'))),
                const SizedBox(width: 8),
                IconButton.outlined(tooltip: 'آخر نص ساعة', onPressed: () => setState(_lastHalfHour), icon: const Icon(Icons.update)),
              ]),
            ]),
          ),
          if (_busy) const LinearProgressIndicator(),
          if (_error != null) MessageBanner(_error!),
          if (_none != null) MessageBanner(_none!, kind: BannerKind.warning),
          if (_found?.isNotEmpty ?? false) ...[
            if (_total > _found!.length) MessageBanner('$_total فاتورة، ومعروض ${_found!.length} بس. ضيّق الوقت.', kind: BannerKind.warning),
            SectionTitle('الفواتير', trailing: Pill('$_total', tone: Tone.accent)),
            for (final s in _found!) InvoiceTile(s, seconds: true, selected: _selected == s['id'], onTap: () => _open(s['id'])),
          ] else if (_found == null && !_busy && _error == null)
            const Padding(padding: EdgeInsets.only(top: 16), child: EmptyState(icon: Icons.schedule, title: 'شو انباع بهالوقت؟', message: 'اكتب الوقت من تسجيل الكاميرا، وإذا بدّك اكتب الصنف.')),
        ],
        details: _invoice != null
            ? [InvoiceSummary(_invoice!)]
            : [_loadingInvoice ? const LinearProgressIndicator() : const EmptyState(icon: Icons.receipt_long_outlined, title: 'اختار فاتورة', message: 'أصنافها بتطلع هون.')],
      );

  Widget _timeField(String key, TextEditingController c, String label) => TextField(
      key: Key(key),
      controller: c,
      textDirection: TextDirection.ltr,
      textAlign: TextAlign.center,
      keyboardType: TextInputType.datetime,
      onSubmitted: (_) => _search(),
      style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700),
      decoration: InputDecoration(labelText: label));
}
