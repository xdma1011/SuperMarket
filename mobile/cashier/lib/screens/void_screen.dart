import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import '../src/models.dart';

/// إلغاء فاتورة كاملة: بحث، ملخّص، سبب، تأكيد. بنت بس، والسيرفر هو اللي بيعكس المخزون والمصاري.
class VoidScreen extends StatefulWidget {
  final CashierStore store;
  const VoidScreen({super.key, required this.store});
  @override
  State<VoidScreen> createState() => _VoidScreenState();
}

class _VoidScreenState extends State<VoidScreen> {
  static const _reasons = {'CashierError': 'خطأ من الكاشير', 'CustomerCancelled': 'الزبون ألغى الشراء', 'SystemError': 'خطأ نظام', 'Other': 'سبب تاني'};
  static const _completed = 'مكتملة';
  final _search = TextEditingController(), _notes = TextEditingController();
  List<dynamic>? _found;
  Map<String, dynamic>? _invoice;
  String _reason = 'CashierError';
  bool _busy = false;
  (String, BannerKind)? _message;

  @override
  void dispose() {
    _search.dispose();
    _notes.dispose();
    super.dispose();
  }

  Future<void> _run(Future<void> Function() work) async {
    if (_busy) return;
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

  Future<void> _find() => _run(() async {
        final r = await widget.store.api.get('/sales', {'pageNumber': 1, 'pageSize': 20, 'search': _search.text.trim(), 'branchId': widget.store.branchId});
        _found = r['items'];
        _invoice = null;
      });

  Future<void> _open(String id) => _run(() async {
        _invoice = null;
        _invoice = await widget.store.api.get('/sales/$id');
      });

  Future<void> _submit() async {
    final invoice = _invoice;
    if (_busy || invoice == null) return;
    final ok = await askYesNo(context,
        title: 'إلغاء الفاتورة ${invoice['invoiceNumber']}؟',
        body: 'إلغاء نهائي: البضاعة بترجع للمخزون، والدفعات وحركة الدرج بينعكسوا فورًا.',
        yes: 'الغِ الفاتورة',
        no: 'رجوع',
        yesKey: const Key('confirmVoid'));
    if (!ok || !mounted) return;
    await _run(() async {
      final notes = _notes.text.trim();
      final r = await widget.store.api.post('/sales/${invoice['id']}/void', {'reason': _reason, 'notes': notes.isEmpty ? null : notes});
      _invoice = null;
      _found = null;
      _notes.clear();
      _search.clear();
      _reason = 'CashierError';
      _message = ('انلغت الفاتورة ${r['invoiceNumber']}. رجّع للزبون من الدرج: ${Dec.json(r['cashReturnedToDrawer']).money} د.أ', BannerKind.success);
    });
  }

  @override
  Widget build(BuildContext context) => TwoPane(
        showDetails: _invoice != null,
        list: [
          TextField(
              key: const Key('voidSearch'),
              controller: _search,
              onSubmitted: (_) => _find(),
              textInputAction: TextInputAction.search,
              decoration: InputDecoration(
                  hintText: 'رقم الفاتورة أو رقم الزبون',
                  prefixIcon: const Icon(Icons.receipt_long_outlined),
                  suffixIcon: IconButton(tooltip: 'ابحث', onPressed: _busy ? null : _find, icon: const Icon(Icons.search)))),
          if (_busy) const LinearProgressIndicator(),
          if (_message != null) MessageBanner(_message!.$1, kind: _message!.$2),
          if (_found == null)
            const Padding(
                padding: EdgeInsets.only(top: 40),
                child: EmptyState(icon: Icons.block, title: 'أي فاتورة بدّك تلغي؟', message: 'الإلغاء بيمسح الفاتورة كلها. إذا الزبون رجّع صنف واحد، استعمل الإرجاع.'))
          else if (_found!.isEmpty)
            const EmptyState(icon: Icons.search_off, title: 'ما في فاتورة بهالرقم')
          else
            for (final s in _found!) InvoiceTile(s, selected: _invoice?['id'] == s['id'], onTap: _busy ? null : () => _open(s['id'])),
        ],
        details: _invoice == null ? const [EmptyState(icon: Icons.touch_app_outlined, title: 'اختار فاتورة', message: 'تفاصيلها بتطلع هون قبل ما تلغيها.')] : _details(_invoice!),
        onBack: () => setState(() => _invoice = null),
      );

  List<Widget> _details(Map<String, dynamic> invoice) => [
        InvoiceSummary(invoice),
        if (invoice['statusTitle'] != _completed)
          MessageBanner('حالة الفاتورة "${invoice['statusTitle']}". الإلغاء بيمشي بس على فاتورة مكتملة بلا إرجاع، والسيرفر رح يرفضه.', kind: BannerKind.warning),
        const SectionTitle('سبب الإلغاء'),
        Wrap(spacing: 8, runSpacing: 8, children: [for (final e in _reasons.entries) ChoicePill(e.value, selected: _reason == e.key, onTap: () => setState(() => _reason = e.key))]),
        TextField(key: const Key('voidNotes'), controller: _notes, minLines: 1, maxLines: 3, decoration: const InputDecoration(labelText: 'ملاحظة (اختياري)', prefixIcon: Icon(Icons.edit_note))),
        FilledButton.icon(
            key: const Key('submitVoid'),
            style: FilledButton.styleFrom(backgroundColor: AppColors.red),
            onPressed: _busy ? null : _submit,
            icon: const Icon(Icons.block),
            label: const Text('إلغاء الفاتورة')),
      ];
}

/// قائمة وتفاصيل: جنب بعض على شاشة عريضة، وعلى التلفون التفاصيل بتحل محل القائمة.
class TwoPane extends StatelessWidget {
  final List<Widget> list, details;
  final bool showDetails;
  final VoidCallback onBack;
  const TwoPane({super.key, required this.list, required this.details, required this.showDetails, required this.onBack});

  static Widget _pane(List<Widget> children) => ListView(
      padding: const EdgeInsets.all(16), children: [for (final c in children) Padding(padding: const EdgeInsets.only(bottom: 12), child: c)]);

  @override
  Widget build(BuildContext context) => LayoutBuilder(builder: (context, box) {
        if (box.maxWidth >= 820) {
          return Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            Expanded(flex: 5, child: _pane(list)),
            const VerticalDivider(width: 1),
            Expanded(flex: 6, child: _pane(details)),
          ]);
        }
        if (!showDetails) return _pane(list);
        return _pane([
          Align(alignment: AlignmentDirectional.centerStart, child: TextButton.icon(onPressed: onBack, icon: const Icon(Icons.arrow_back, size: 20), label: const Text('رجوع للقائمة'))),
          ...details,
        ]);
      });
}

/// فاتورة بنتيجة بحث.
class InvoiceTile extends StatelessWidget {
  final Map<String, dynamic> invoice;
  final bool selected, seconds;
  final VoidCallback? onTap;
  const InvoiceTile(this.invoice, {super.key, this.selected = false, this.seconds = false, this.onTap});

  static Tone toneOf(String? status) => switch (status) { 'مكتملة' => Tone.green, 'ملغاة' || 'ملغية' => Tone.red, _ => Tone.amber };

  @override
  Widget build(BuildContext context) {
    final time = parseUtc(invoice['createdAtUtc']).toLocal().toString();
    final who = [invoice['customerName'], invoice['customerPhone'], invoice['cashierName']].whereType<String>().where((s) => s.trim().isNotEmpty).join(' · ');
    return Card(
      clipBehavior: Clip.antiAlias,
      color: selected ? AppColors.accentSoft : AppColors.surface,
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(16), side: BorderSide(color: selected ? AppColors.accent : AppColors.line, width: selected ? 1.6 : 1)),
      child: InkWell(
        onTap: onTap,
        child: Padding(
          padding: const EdgeInsets.all(12),
          child: Row(children: [
            IconTile(Icons.receipt_long_outlined, tone: toneOf(invoice['statusTitle'])),
            const SizedBox(width: 12),
            Expanded(
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text('${invoice['invoiceNumber']}', textDirection: TextDirection.ltr, style: const TextStyle(fontWeight: FontWeight.w700)),
                Text(seconds ? time.substring(11, 19) : time.substring(0, 16), textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
                if (who.isNotEmpty) Text(who, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
              ]),
            ),
            const SizedBox(width: 8),
            Column(crossAxisAlignment: CrossAxisAlignment.end, children: [
              Text(Dec.json(invoice['totalAmount']).money, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700)),
              const SizedBox(height: 4),
              Pill('${invoice['statusTitle']}', tone: toneOf(invoice['statusTitle'])),
            ]),
          ]),
        ),
      ),
    );
  }
}

/// رأس الفاتورة وأصنافها، قراءة بس.
class InvoiceSummary extends StatelessWidget {
  final Map<String, dynamic> invoice;
  const InvoiceSummary(this.invoice, {super.key});

  @override
  Widget build(BuildContext context) {
    final items = invoice['items'] as List, returned = Dec.json(invoice['totalReturnedAmount']);
    return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
      HeroCard(
        label: 'فاتورة \u2066${invoice['invoiceNumber']}\u2069',
        value: Dec.json(invoice['totalAmount']).money,
        badge: Pill('${invoice['statusTitle']}', tone: InvoiceTile.toneOf(invoice['statusTitle'])),
        footer: HeroFacts([
          ('صنف', '${items.length}'),
          ('الوقت', parseUtc(invoice['createdAtUtc']).toLocal().toString().substring(5, 16)),
          if (returned.isPositive) ('مرتجع', returned.money),
        ]),
      ),
      const SizedBox(height: 12),
      Panel(
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 4),
        child: Column(children: [
          for (final (n, i) in items.indexed) ...[
            if (n > 0) const Divider(),
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 10),
              child: Row(children: [
                Expanded(
                  child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                    Text('${i['productName']}', style: const TextStyle(fontWeight: FontWeight.w700)),
                    Text('${Dec.json(i['quantity'])} × ${Dec.json(i['unitPriceSnapshot']).money}', textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
                  ]),
                ),
                const SizedBox(width: 12),
                Text(Dec.json(i['lineTotal']).money, textDirection: TextDirection.ltr, style: const TextStyle(fontWeight: FontWeight.w700)),
              ]),
            ),
          ],
        ]),
      ),
    ]);
  }
}

/// اختيار واحد من كذا.
class ChoicePill extends StatelessWidget {
  final String label;
  final bool selected;
  final VoidCallback onTap;
  final IconData? icon;
  const ChoicePill(this.label, {super.key, required this.selected, required this.onTap, this.icon});

  @override
  Widget build(BuildContext context) => ChoiceChip(
      avatar: icon == null ? null : Icon(icon, size: 18, color: selected ? Colors.white : AppColors.ink2),
      showCheckmark: false,
      label: Text(label),
      selected: selected,
      padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 9),
      labelStyle: TextStyle(fontFamily: 'packages/spkt_core/NotoSansArabic', fontWeight: selected ? FontWeight.w700 : FontWeight.w400, color: selected ? Colors.white : AppColors.ink),
      onSelected: (_) => onTap());
}
