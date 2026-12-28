import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';

class ClosingScreen extends StatefulWidget {
  final CashierStore store;
  const ClosingScreen({super.key, required this.store});
  @override
  State<ClosingScreen> createState() => _ClosingScreenState();
}

class _ClosingScreenState extends State<ClosingScreen> {
  static const _notes = [50, 20, 10, 5, 1];
  final _counts = {for (final n in _notes) n: TextEditingController()};
  final _coins = TextEditingController(), _bags = TextEditingController();
  List<TextEditingController> get _cashFields => [..._counts.values, _coins, _bags];

  // مرة وحدة لكل تقفيل: بعد ما نطلب إعادة العدّ، اللي بيكتبه بينحفظ مهما كان.
  bool _recounted = false;
  final _other = <String, TextEditingController>{};
  final _scroll = ScrollController();

  // نفس المفتاح لحد ما ينجح: إعادة المحاولة بعد انقطاع ما بتعمل وردية وهمية.
  String _requestId = newRequestId();
  bool _busy = false;
  (String, BannerKind)? _message;
  Map<String, dynamic>? _result;

  @override
  void dispose() {
    _scroll.dispose();
    for (final c in [..._cashFields, ..._other.values]) {
      c.dispose();
    }
    super.dispose();
  }

  /// null = مكتوب إشي مش رقم. الخانة الفاضية صفر.
  int? _count(int note) {
    final text = _counts[note]!.text.trim();
    if (text.isEmpty) return 0;
    final n = Dec.tryParseInput(text);
    return n == null ? null : int.tryParse('$n');
  }

  Dec? _amount(TextEditingController c) {
    if (c.text.trim().isEmpty) return Dec.zero;
    final v = Dec.tryParseInput(c.text);
    return v == null || v.isNegative ? null : v;
  }

  Dec _line(int note) => Dec.json(note) * Dec.json(_count(note) ?? 0);
  Dec get _total => sumDec([for (final n in _notes) _line(n), _amount(_coins) ?? Dec.zero, _amount(_bags) ?? Dec.zero]);

  Future<bool> _ask(String title, String text, String no, String yes, {bool preferNo = false}) async =>
      await showDialog<bool>(
        context: context,
        builder: (context) => AlertDialog(title: Text(title), content: Text(text), actions: [
          for (final (key, value, label) in preferNo ? [('dialogYes', true, yes), ('dialogNo', false, no)] : [('dialogNo', false, no), ('dialogYes', true, yes)])
            if (value != preferNo)
              FilledButton(key: Key(key), onPressed: () => Navigator.pop(context, value), child: Text(label))
            else
              TextButton(key: Key(key), onPressed: () => Navigator.pop(context, value), child: Text(label)),
        ]),
      ) ??
      false;

  /// الزر تحت والنتيجة فوق: على التلفون لازم نرجّعه لفوق وإلا ما بيشوفها.
  Future<void> _submit() async {
    await _close();
    if (mounted && (_message != null || _result != null) && _scroll.hasClients) _scroll.jumpTo(0);
  }

  Future<void> _close() async {
    final store = widget.store;
    if (_cashFields.every((c) => c.text.trim().isEmpty)) {
      return setState(() => _message = ('اكتب عدد كل فئة. إذا الصندوق فاضي، اكتب 0 بأي خانة.', BannerKind.error));
    }
    for (final n in _notes) {
      if (_count(n) == null) return setState(() => _message = ('عدد ورق الـ$n لازم يكون رقم صحيح.', BannerKind.error));
    }
    if (_amount(_coins) == null || _amount(_bags) == null) return setState(() => _message = ('مبلغ الفراطة مش رقم صحيح.', BannerKind.error));
    final cash = _total;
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
        final ok = await _ask(
            'فيه بيعات ما وصلت',
            '${waiting.length} بيعة قبضت فيها ${amount.money} د.أ لسا ما وصلت للسيرفر. بتنبعت لحالها بعدين، والإدارة بيوصلها إنها كانت معلّقة.',
            'إلغاء',
            'كمّل التقفيل');
        if (!ok || !mounted) return;
      }
      if (store.held.isNotEmpty) {
        final ok = await _ask('فيه فواتير معلّقة', 'عندك ${store.held.length} فاتورة معلّقة ما انباعت. إذا الزبون دفع، ارجع بيعها أول. إذا كمّلت بتطلع للإدارة بملخّص الوردية.', 'إلغاء', 'كمّل التقفيل');
        if (!ok || !mounted) return;
      }
      await store.refreshOrders().timeout(const Duration(seconds: 5), onTimeout: () {});
      if (!mounted) return;
      final outside = [for (final o in store.orders) if (o['delivery'] != null) o['delivery']];
      if (outside.isNotEmpty) {
        final ok = await _ask(
            'السائق لسا برّا',
            '${[for (final d in outside) '${d['driverName']}: لازم يرجّع ${(Dec.json(d['amountDue']) + Dec.json(d['changeFloat'])).money} د.أ'].join('\n')}\n\nمصاريه مش بالصندوق هلق، فما بتعمل عجز. اللي بيستلمها بتنحسب على ورديته.',
            'بستنّاه',
            'كمّل التقفيل');
        if (!ok || !mounted) return;
      }
      // البلاغات لازم توصل قبل التقفيل، وإلا بتنحسب على الوردية الجاية. تأخيرها ما بيوقّف التقفيل.
      await store.reportLeftHeld().timeout(const Duration(seconds: 10), onTimeout: () {}).catchError((Object e) => debugPrint('held: $e'));
      if (!mounted) return;
      final day = store.now().toLocal();
      Future<dynamic> send() => store.api.post('/cash-closings', {
        'branchId': store.branchId,
        'businessDate': day.toIso8601String().substring(0, 10),
        'countedCash': cash.toJson(),
        'countedDetails': details,
        'pendingSalesCount': waiting.length,
        'pendingSalesAmount': amount.toJson(),
        'clientRequestId': _requestId,
        'breakdown': {
          'notes': [for (final n in _notes) {'value': n, 'count': _count(n)}],
          'coins': _amount(_coins)!.toJson(),
          'coinBags': _amount(_bags)!.toJson(),
        },
        'warnOnLargeDifference': !_recounted,
      });
      dynamic r;
      try {
        r = await send();
      } on ApiException catch (e) {
        if (e.code != 'CashClosing.RecountNeeded') rethrow;
        _recounted = true;
        if (!mounted) return;
        // بلا أي تلميح عن الفرق. "أعيد العدّ" بيرجّعه للخانات زي ما هي ليصلّح.
        if (!await _ask('عُدّ مرة تانية', 'في فرق كبير. راجع عدد كل فئة، وتأكد إنك ما كتبت صفر زيادة أو نسيت رزمة.', 'أعيد العدّ', 'متأكد من العدّ، قفّل', preferNo: true)) return;
        r = await send();
      }
      _requestId = newRequestId();
      _recounted = false;
      if (!mounted) return;
      for (final c in [..._cashFields, ..._other.values]) {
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
    // Enter وTab بيمشوا على الخانات بالترتيب؛ بلا المجموعة كان Enter يطلع على القائمة الجانبية ويسكّر الشاشة بنص العدّ.
    return FocusTraversalGroup(
        policy: WidgetOrderTraversalPolicy(),
        child: Center(
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 520),
        child: ListView(controller: _scroll, padding: const EdgeInsets.all(16), children: [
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
                Expanded(child: Text('عُدّ الكاش اللي بالصندوق فئة فئة، والجهاز بيجمع. المطابقة عند الإدارة.', style: TextStyle(color: AppColors.ink2))),
              ]),
              const SizedBox(height: 20),
              for (final n in _notes)
                Padding(
                  padding: const EdgeInsets.only(bottom: 10),
                  child: Row(children: [
                    SizedBox(width: 74, child: Text('$n د.أ', style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w700))),
                    Expanded(
                      child: TextField(
                          key: Key('note$n'),
                          controller: _counts[n],
                          keyboardType: TextInputType.number,
                          inputFormatters: [FilteringTextInputFormatter.allow(RegExp('[0-9٠-٩]')), LengthLimitingTextInputFormatter(5)],
                          textInputAction: TextInputAction.next,
                          onChanged: (_) => setState(() {}),
                          decoration: const InputDecoration(labelText: 'كم ورقة', prefixIcon: Icon(Icons.payments_outlined))),
                    ),
                    SizedBox(width: 104, child: Text(_line(n).money, textAlign: TextAlign.end, style: const TextStyle(color: AppColors.ink2))),
                  ]),
                ),
              for (final (key, c, label) in [('coins', _coins, 'فراطة (المبلغ)'), ('coinBags', _bags, 'أكياس فراطة (المبلغ)')])
                Padding(
                  padding: const EdgeInsets.only(bottom: 10),
                  child: TextField(
                      key: Key(key),
                      controller: c,
                      keyboardType: number,
                      textInputAction: TextInputAction.next,
                      onChanged: (_) => setState(() {}),
                      decoration: InputDecoration(labelText: label, suffixText: 'د.أ', prefixIcon: Icon(key == 'coins' ? Icons.toll_outlined : Icons.shopping_bag_outlined))),
                ),
              Row(children: [
                const Expanded(child: Text('المجموع', style: TextStyle(fontSize: 17, fontWeight: FontWeight.w700))),
                Text('${_total.money} د.أ', key: const Key('countedTotal'), style: const TextStyle(fontSize: 26, fontWeight: FontWeight.w800)),
              ]),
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
    ));
  }
}
