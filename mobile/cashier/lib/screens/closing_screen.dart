import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';

class ClosingScreen extends StatefulWidget {
  final CashierStore store;
  const ClosingScreen({super.key, required this.store});
  @override
  State<ClosingScreen> createState() => _ClosingScreenState();
}

class _ClosingScreenState extends State<ClosingScreen> {
  final _cash = TextEditingController();
  final _other = <String, TextEditingController>{};

  // نفس المفتاح لحد ما ينجح: إعادة المحاولة بعد انقطاع ما بتعمل وردية وهمية.
  String _requestId = newRequestId();
  bool _busy = false;
  (String, BannerKind)? _message;
  Map<String, dynamic>? _result;

  @override
  void dispose() {
    _cash.dispose();
    for (final c in _other.values) {
      c.dispose();
    }
    super.dispose();
  }

  Future<void> _submit() async {
    final store = widget.store;
    final cash = Dec.tryParseInput(_cash.text);
    if (cash == null || cash.isNegative) return setState(() => _message = ('اكتب الكاش المعدود: رقم موجب أو صفر.', BannerKind.error));
    final details = <Map<String, dynamic>>[];
    for (final m in store.paymentMethods.where((m) => !m.isCash)) {
      final text = _other[m.id]?.text.trim() ?? '';
      if (text.isEmpty) continue;
      final amount = Dec.tryParseInput(text);
      if (amount == null || amount.isNegative) return setState(() => _message = ('مبلغ ${m.title} مش رقم صحيح.', BannerKind.error));
      details.add({'paymentMethodId': m.id, 'countedAmount': amount.toJson()});
    }
    setState(() {
          _busy = true;
          _message = null;
          _result = null;
        });
    try {
      // البيعات المعلّقة أول، عشان ما تطلع "زيادة" وهمية هون و"عجز" بالوردية الجاية.
      await store.sendPending().timeout(const Duration(seconds: 25), onTimeout: () {});
      final waiting = [...store.pending];
      final amount = sumDec(waiting.map((s) => s.paid));
      if (!mounted) return;
      if (waiting.isNotEmpty) {
        final ok = await showDialog<bool>(
          context: context,
          builder: (context) => AlertDialog(
            title: const Text('فيه بيعات ما وصلت'),
            content: Text('${waiting.length} بيعة قبضت فيها ${amount.money} د.أ لسا ما وصلت للسيرفر. بتنبعت لحالها بعدين، والإدارة بيوصلها إنها كانت معلّقة.'),
            actions: [
              TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('إلغاء')),
              FilledButton(onPressed: () => Navigator.pop(context, true), child: const Text('كمّل التقفيل')),
            ],
          ),
        );
        if (ok != true) return;
      }
      final day = store.now().toLocal();
      final r = await store.api.post('/cash-closings', {
        'branchId': store.branchId,
        'businessDate': day.toIso8601String().substring(0, 10),
        'countedCash': cash.toJson(),
        'countedDetails': details,
        'pendingSalesCount': waiting.length,
        'pendingSalesAmount': amount.toJson(),
        'clientRequestId': _requestId,
      });
      _requestId = newRequestId();
      if (!mounted) return;
      _cash.clear();
      for (final c in _other.values) {
        c.clear();
      }
      setState(() {
          _result = r;
          _message = ('تم التقفيل.', BannerKind.success);
        });
    } catch (e) {
      if (mounted) setState(() => _message = (errorText(e), BannerKind.error));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    const number = TextInputType.numberWithOptions(decimal: true);
    // تقفيل أعمى: السيرفر ما بيبعت الفرق إلا للي معه صلاحية مراجعته؛ للكاشير بيبين المعدود بس.
    final variance = _result?['variance'] == null ? null : Dec.json(_result!['variance']);
    return Center(
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 520),
        child: ListView(padding: const EdgeInsets.all(16), children: [
          if (_result != null && variance == null) ...[
            HeroCard(
              label: 'انحفظ التقفيل',
              value: Dec.json(_result!['countedCash']).money,
              unit: 'د.أ',
              footer: const Text('هاد الكاش اللي عدّيته. سلّمه، والمطابقة عند الإدارة.'),
            ),
            const SizedBox(height: 12),
          ],
          if (variance != null) ...[
            HeroCard(
              label: variance.isZero ? 'الصندوق' : (variance.isNegative ? 'عجز' : 'زيادة'),
              value: variance.isZero ? 'مطابق' : variance.money,
              unit: variance.isZero ? null : 'د.أ',
              colors: variance.isNegative ? HeroCard.bad : (variance.isZero ? HeroCard.good : HeroCard.brand),
              footer: HeroFacts([('المتوقّع', Dec.json(_result!['expectedCash']).money), ('المعدود', Dec.json(_result!['countedCash']).money)]),
            ),
            const SizedBox(height: 12),
          ],
          if (_message != null) ...[MessageBanner(_message!.$1, kind: _message!.$2), const SizedBox(height: 12)],
          Panel(
            padding: const EdgeInsets.all(20),
            child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
              const Row(children: [
                IconTile(Icons.point_of_sale),
                SizedBox(width: 12),
                Expanded(child: Text('عُدّ الكاش اللي بالصندوق واكتبه بالضبط زي ما طلع معك. المطابقة عند الإدارة.', style: TextStyle(color: AppColors.ink2))),
              ]),
              const SizedBox(height: 20),
              TextField(
                  key: const Key('countedCash'),
                  controller: _cash,
                  keyboardType: number,
                  style: const TextStyle(fontSize: 24, fontWeight: FontWeight.w700),
                  decoration: const InputDecoration(labelText: 'الكاش المعدود', suffixText: 'د.أ', prefixIcon: Icon(Icons.payments_outlined))),
              for (final m in widget.store.paymentMethods.where((m) => !m.isCash)) ...[
                const SizedBox(height: 12),
                TextField(
                    controller: _other.putIfAbsent(m.id, TextEditingController.new),
                    keyboardType: number,
                    decoration: InputDecoration(labelText: '${m.title} (اختياري)', suffixText: 'د.أ', prefixIcon: Icon(m.title == 'فيزا' ? Icons.credit_card : Icons.phone_iphone))),
              ],
              const SizedBox(height: 20),
              FilledButton(key: const Key('close'), onPressed: _busy ? null : _submit, child: Text(_busy ? 'جارٍ التقفيل…' : 'قفّل الصندوق')),
            ]),
          ),
        ]),
      ),
    );
  }
}
