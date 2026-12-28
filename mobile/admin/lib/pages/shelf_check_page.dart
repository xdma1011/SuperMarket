import 'dart:async';
import 'dart:math';

import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../shop_clock.dart';
import 'shelf_scan_page.dart';

/// فحص الرف: كم لازم يكون من الصنف هلق، والمدير بيعدّ وهو واقف. **ما بيلمس المخزون أبدًا** (ممكن في كرتونة ما انتبه عليها):
/// النتيجة ملاحظة على هالتلفون بس، والتعديل الحقيقي من الجرد بلوحة الإدارة.
class ShelfCheckPage extends StatefulWidget {
  final ApiClient api;
  final String branchId;
  final ShopClock clock;
  final Random? random;

  /// بيفتح الكاميرا فورًا (زر المسح بصفحة "اليوم").
  final bool scan;
  final Widget Function(ValueChanged<String> onCode)? camera;
  const ShelfCheckPage({super.key, required this.api, required this.branchId, required this.clock, this.random, this.scan = false, this.camera});
  @override
  State<ShelfCheckPage> createState() => _ShelfCheckPageState();
}

class _ShelfCheckPageState extends State<ShelfCheckPage> {
  static const _suggested = 5, _fromTop = 30, _shown = 40;
  late final _random = widget.random ?? Random();
  final _search = TextEditingController();
  late final _notes = ShelfNotes(widget.api.session?.userId ?? '', widget.branchId);
  List<Json> _saved = [], _picks = [];
  String _query = '';

  /// الباركود مش بقائمة المخزون، فبينسأل السيرفر عنه.
  String? _barcodeProduct;
  Timer? _typing;

  @override
  void initState() {
    super.initState();
    _notes.read().then((v) {
      if (mounted) setState(() => _saved = v);
    });
    if (widget.scan) WidgetsBinding.instance.addPostFrameCallback((_) => _scan());
  }

  @override
  void dispose() {
    _typing?.cancel();
    _search.dispose();
    super.dispose();
  }

  Future<List<Json>> _stock() async {
    final all = <Json>[];
    for (var number = 1;; number++) {
      final r = await widget.api.get('/inventory/current-stock', {'branchId': widget.branchId, 'pageNumber': number, 'pageSize': 500});
      final items = (r['items'] as List).cast<Json>();
      all.addAll([for (final i in items) {...i, 'fold': foldForSearch('${i['productName']} ${i['categoryName']}')}]);
      if (items.isEmpty || all.length >= (r['totalCount'] as int)) return all;
    }
  }

  Future<dynamic> _sold(DateTime from, int size, [String? name]) =>
      widget.api.get('/reports/products/consumption-levels', {'branchId': widget.branchId, 'fromUtc': from.toIso8601String(), 'pageNumber': 1, 'pageSize': size, 'search': name});

  void _shuffle(List<Json> stock, List<dynamic> top) {
    final sold = {for (final t in top) if (Dec.json(t['quantitySold']).isPositive) t['productId']};
    _picks = ([for (final s in stock) if (sold.contains(s['productId'])) s]..shuffle(_random)).take(_suggested).toList();
  }

  void _typed(String text) {
    setState(() {
      _query = foldForSearch(text).trim();
      _barcodeProduct = null;
    });
    _typing?.cancel();
    if (!RegExp(r'^\d{6,}$').hasMatch(_query)) return;
    final code = _query;
    _typing = Timer(const Duration(milliseconds: 400), () async {
      try {
        final p = await _byBarcode(code);
        if (mounted && _query == code) setState(() => _barcodeProduct = p?['productId']);
      } on ApiException catch (e) {
        debugPrint('barcode: $e');
      }
    });
  }

  /// null = مش معرّف. الكاميرا بتقرا UPC بـ12 رقم، وقارئ الكاشير ممكن سجّله بصفر بالأول (أو العكس).
  Future<Json?> _byBarcode(String code) async {
    for (final c in [code, if (RegExp(r'^\d{12}$').hasMatch(code)) '0$code', if (RegExp(r'^0\d{12}$').hasMatch(code)) code.substring(1)]) {
      try {
        return await widget.api.get('/products/by-barcode/${Uri.encodeComponent(c)}');
      } on ApiException catch (e) {
        if (e.status != 404) rethrow;
      }
    }
    return null;
  }

  Future<void> _scan() => Navigator.push(
      context,
      MaterialPageRoute<void>(
          builder: (_) => ShelfScanPage(
              camera: widget.camera,
              onCode: (context, code) async {
                final p = await _byBarcode(code);
                if (p == null) return 'الباركود $code مش معرّف على ولا صنف. دوّر عليه بالاسم.';
                if (context.mounted) await _open(p, context);
                return null;
              })));

  List<Json> _found(List<Json> stock) {
    final words = _query.split(RegExp(r'\s+'));
    return [for (final s in stock) if (s['productId'] == _barcodeProduct || words.every((w) => (s['fold'] as String).contains(w))) s];
  }

  Future<void> _open(Json item, [BuildContext? over]) async {
    final note = await showModalBottomSheet<Json>(
      context: over ?? context,
      showDragHandle: true,
      isScrollControlled: true,
      useSafeArea: true,
      backgroundColor: AppColors.surface,
      builder: (context) => Padding(
        padding: EdgeInsets.only(bottom: MediaQuery.viewInsetsOf(context).bottom),
        child: _ItemSheet(load: () => _live(item)),
      ),
    );
    if (note == null) return;
    final saved = await _notes.add(note);
    if (mounted) setState(() => _saved = saved);
  }

  /// الرقم لحظة ما فتح الصنف، مش من القائمة اللي تحمّلت قبل: الكاشير عم يبيع وهو عم يعدّ.
  Future<_Live> _live(Json item) async {
    final name = item['productName'] as String, id = item['productId'];
    final d = await Future.wait<dynamic>([
      widget.api.get('/inventory/current-stock', {'branchId': widget.branchId, 'pageNumber': 1, 'pageSize': 100, 'search': name}),
      widget.api.get('/products/$id/units'),
      _sold(widget.clock.todayStartUtc, 100, name),
    ]);
    final now = (d[0]['items'] as List).where((i) => i['productId'] == id).firstOrNull ?? (await _stock()).where((i) => i['productId'] == id).firstOrNull;
    final bigger = [for (final u in d[1] as List) if (Dec.json(u['conversionFactorToBase']) > Dec.one) u]
      ..sort((a, b) => Dec.json(b['conversionFactorToBase']).compareTo(Dec.json(a['conversionFactorToBase'])));
    return _Live(
      id: id,
      name: name,
      // معرّف بس ما دخل المخزون أبدًا: المتوقع صفر، وإذا هو على الرف فهاي بحد ذاتها معلومة.
      unit: now?['baseUnitName'] ?? (d[1] as List).where((u) => Dec.json(u['conversionFactorToBase']) == Dec.one).firstOrNull?['unitName'] ?? '',
      quantity: Dec.json(now?['quantityOnHand']),
      soldToday: Dec.json((d[2]['items'] as List).where((i) => i['productId'] == id).firstOrNull?['quantitySold']),
      pack: bigger.isEmpty ? null : bigger.first['unitName'],
      packSize: bigger.isEmpty ? Dec.one : Dec.json(bigger.first['conversionFactorToBase']),
    );
  }

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: const Text('فحص الرف')),
        body: SafeArea(
          child: Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 760),
              child: Loader<List<dynamic>>(
                load: () async {
                  final d = await Future.wait<dynamic>([_stock(), _sold(widget.clock.todayStartUtc.subtract(const Duration(days: 6)), _fromTop)]);
                  _shuffle(d[0], d[1]['items']);
                  return d;
                },
                builder: (context, d, _) => _content(d[0], d[1]['items']),
              ),
            ),
          ),
        ),
      );

  Widget _content(List<Json> stock, List<dynamic> top) {
    final found = _query.isEmpty ? const <Json>[] : _found(stock);
    return page([
      FilledButton.icon(
          key: const Key('scan'),
          style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(60)),
          onPressed: _scan,
          icon: const Icon(Icons.qr_code_scanner, size: 28),
          label: const Text('امسح باركود وعدّ')),
      TextField(
        key: const Key('shelfSearch'),
        controller: _search,
        onChanged: _typed,
        decoration: InputDecoration(
          hintText: 'أو اكتب اسم الصنف أو الباركود',
          prefixIcon: const Icon(Icons.search),
          suffixIcon: _search.text.isEmpty
              ? null
              : IconButton(
                  tooltip: 'امسح',
                  icon: const Icon(Icons.close),
                  onPressed: () {
                    _search.clear();
                    _typed('');
                  }),
        ),
      ),
      if (_query.isNotEmpty) ...[
        if (found.isEmpty) const Panel(child: Text('ما لقينا صنف بهالاسم أو الباركود بهالفرع.', textAlign: TextAlign.center)) else _list(found.take(_shown).toList()),
        if (found.length > _shown) Text('في ${found.length - _shown} غيرهم. اكتب أكتر من الاسم.', textAlign: TextAlign.center, style: const TextStyle(color: AppColors.ink2)),
      ] else ...[
        const Text('الفحص ملاحظة إلك بس، وما بيغيّر المخزون. للتعديل: «الجرد» بلوحة الإدارة.', style: TextStyle(color: AppColors.ink2)),
        if (_picks.isNotEmpty) ...[
          SectionTitle('افحص هدول هلق', trailing: TextButton.icon(key: const Key('shuffle'), onPressed: () => setState(() => _shuffle(stock, top)), icon: const Icon(Icons.shuffle, size: 18), label: const Text('غيّرهم'))),
          const Text('عشوائي من أكثر الأصناف بيعًا آخر 7 أيام.', style: TextStyle(fontSize: 13, color: AppColors.ink2)),
          _list(_picks),
        ],
        if (_saved.isNotEmpty) const SectionTitle('آخر الفحوصات'),
        for (final n in _saved) _note(n, stock),
      ],
    ]);
  }

  Widget _list(List<Json> items) => Panel(
        padding: EdgeInsets.zero,
        child: Column(children: [
          for (final (i, s) in items.indexed) ...[
            if (i > 0) const Divider(height: 1),
            ListTile(
              key: Key('item-${s['productId']}'),
              title: Text(s['productName'], style: const TextStyle(fontWeight: FontWeight.w700)),
              subtitle: Text(s['categoryName'], style: const TextStyle(fontSize: 13)),
              trailing: Row(mainAxisSize: MainAxisSize.min, children: [
                Amount('${Dec.json(s['quantityOnHand'])}', size: 18, color: Dec.json(s['quantityOnHand']).isNegative ? AppColors.red : null),
                const SizedBox(width: 6),
                Text(s['baseUnitName'], style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
              ]),
              onTap: () => _open(s),
            ),
          ],
        ]),
      );

  Widget _note(Json n, List<Json> stock) {
    final diff = Dec.json(n['found']) - Dec.json(n['expected']);
    final item = stock.where((s) => s['productId'] == n['productId']).firstOrNull;
    return Panel(
      padding: const EdgeInsetsDirectional.fromSTEB(14, 8, 4, 8),
      child: Row(children: [
        Expanded(
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(n['name'], style: const TextStyle(fontWeight: FontWeight.w700)),
            const SizedBox(height: 4),
            Wrap(spacing: 8, runSpacing: 4, crossAxisAlignment: WrapCrossAlignment.center, children: [
              Pill(_result(diff, n['unit']), tone: _tone(diff)),
              Text('${widget.clock.show(n['atUtc'])} · لازم ${n['expected']}، لقيت ${n['found']}', style: const TextStyle(fontSize: 12.5, color: AppColors.ink2)),
            ]),
          ]),
        ),
        if (item != null) IconButton(tooltip: 'افحصه مرة تانية', icon: const Icon(Icons.refresh), onPressed: () => _open(item)),
        IconButton(
            tooltip: 'امسح الملاحظة',
            icon: const Icon(Icons.close, size: 20),
            onPressed: () async {
              final saved = await _notes.remove(n);
              if (mounted) setState(() => _saved = saved);
            }),
      ]),
    );
  }
}

String _result(Dec diff, String unit) => diff.isZero ? 'مطابق' : '${diff.isNegative ? 'ناقص' : 'زايد'} ${diff.isNegative ? -diff : diff} $unit';
Tone _tone(Dec diff) => diff.isZero ? Tone.green : (diff.isNegative ? Tone.red : Tone.amber);

class _Live {
  final String id, name, unit;
  final String? pack;
  final Dec quantity, soldToday, packSize;
  const _Live({required this.id, required this.name, required this.unit, required this.quantity, required this.soldToday, required this.pack, required this.packSize});

  /// "3 كرتونة + 4 حبة" - هيك بينعدّ الرف فعليًا.
  String? get asPacks {
    if (pack == null || quantity < packSize) return null;
    final packs = quantity.floorDiv(packSize), rest = quantity - packs * packSize;
    return '$packs $pack${rest.isZero ? '' : ' + $rest $unit'}';
  }
}

class _ItemSheet extends StatefulWidget {
  final Future<_Live> Function() load;
  const _ItemSheet({required this.load});
  @override
  State<_ItemSheet> createState() => _ItemSheetState();
}

class _ItemSheetState extends State<_ItemSheet> {
  final _packs = TextEditingController(), _pieces = TextEditingController();
  late Future<_Live> _item = widget.load();

  @override
  void dispose() {
    _packs.dispose();
    _pieces.dispose();
    super.dispose();
  }

  /// null = لسا ما كتب، أو كتب إشي مش رقم.
  Dec? _count(_Live item) {
    if (_packs.text.trim().isEmpty && _pieces.text.trim().isEmpty) return null;
    Dec? read(TextEditingController c) => c.text.trim().isEmpty ? Dec.zero : Dec.tryParseInput(c.text);
    final packs = read(_packs), pieces = read(_pieces);
    return packs == null || pieces == null || packs.isNegative || pieces.isNegative ? null : packs * item.packSize + pieces;
  }

  void _save(_Live item, Dec found) => Navigator.pop<Json>(context, {'productId': item.id, 'name': item.name, 'unit': item.unit, 'expected': '${item.quantity}', 'found': '$found'});

  @override
  Widget build(BuildContext context) => FutureBuilder<_Live>(
        future: _item,
        builder: (context, s) => SingleChildScrollView(
          padding: const EdgeInsets.fromLTRB(20, 0, 20, 24),
          child: s.connectionState != ConnectionState.done
              ? const SizedBox(height: 220, child: Center(child: CircularProgressIndicator()))
              : s.hasError
                  ? Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                      MessageBanner(errorText(s.error!)),
                      const SizedBox(height: 12),
                      OutlinedButton(onPressed: _reload, child: const Text('جرّب مرة تانية')),
                    ])
                  : _body(s.data!),
        ),
      );

  void _reload() => setState(() => _item = widget.load());

  Widget _field(TextEditingController c, String label, String key) => Expanded(
        child: TextField(
            key: Key(key), controller: c, keyboardType: const TextInputType.numberWithOptions(decimal: true), textDirection: TextDirection.ltr, textAlign: TextAlign.center, onChanged: (_) => setState(() {}), decoration: InputDecoration(labelText: label)),
      );

  Widget _body(_Live item) {
    final found = _count(item), diff = found == null ? null : found - item.quantity, packs = item.asPacks;
    return Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
      Row(children: [
        Expanded(child: Text(item.name, style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700))),
        IconButton(tooltip: 'حدّث الرقم', icon: const Icon(Icons.refresh), onPressed: _reload),
      ]),
      const Text('لازم يكون بالمحل والمستودع', textAlign: TextAlign.center, style: TextStyle(color: AppColors.ink2)),
      Row(mainAxisAlignment: MainAxisAlignment.center, crossAxisAlignment: CrossAxisAlignment.baseline, textBaseline: TextBaseline.alphabetic, children: [
        Flexible(child: FittedBox(fit: BoxFit.scaleDown, child: Amount('${item.quantity}', size: 44, color: item.quantity.isNegative ? AppColors.red : AppColors.accent))),
        const SizedBox(width: 8),
        Text(item.unit, style: const TextStyle(fontSize: 18)),
      ]),
      if (packs != null) Text('يعني $packs', textAlign: TextAlign.center, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700)),
      const SizedBox(height: 4),
      Text('انباع اليوم ${item.soldToday} ${item.unit}. كاشير بلا نت بيعاته لسا مش محسوبة.', textAlign: TextAlign.center, style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
      if (item.quantity.isNegative) ...[
        const SizedBox(height: 10),
        const MessageBanner('الرقم سالب: انباع أكتر من المسجّل، يعني على الأغلب في فاتورة شراء ما انسجّلت.', kind: BannerKind.warning),
      ],
      const SizedBox(height: 16),
      if (!item.quantity.isNegative) FilledButton.icon(key: const Key('shelfOk'), onPressed: () => _save(item, item.quantity), icon: const Icon(Icons.check), label: const Text('عدّيته ومطابق')),
      const SizedBox(height: 16),
      const Text('مش مطابق؟ اكتب كم لقيت:'),
      const SizedBox(height: 10),
      Row(children: [
        if (item.pack != null) ...[_field(_packs, item.pack!, 'countPacks'), const SizedBox(width: 10)],
        _field(_pieces, item.unit, 'countPieces'),
      ]),
      if (diff != null) ...[
        const SizedBox(height: 12),
        Center(child: Pill(_result(diff, item.unit), tone: _tone(diff))),
        const SizedBox(height: 12),
        OutlinedButton(key: const Key('shelfSave'), onPressed: () => _save(item, found!), child: const Text('احفظها ملاحظة')),
      ],
    ]);
  }
}

/// ملاحظات الفحص على هالتلفون، لكل مستخدم وفرع. ما بتروح للسيرفر.
class ShelfNotes {
  static const _keep = 50;
  final String _key;
  final _disk = DeviceStore();
  ShelfNotes(String userId, String branchId) : _key = 'shelfNotes.$userId.$branchId';

  Future<List<Json>> read() async => [...?(await _disk.readJson(_key) as List?)?.cast<Json>()];

  /// ملاحظة وحدة لكل صنف: فحص جديد (لقى الكرتونة) بيحل محل القديم.
  Future<List<Json>> add(Json note) async =>
      _write([{...note, 'atUtc': DateTime.now().toUtc().toIso8601String()}, ...(await read()).where((n) => n['productId'] != note['productId'])].take(_keep).toList());

  Future<List<Json>> remove(Json note) async => _write([for (final n in await read()) if (n['productId'] != note['productId']) n]);

  Future<List<Json>> _write(List<Json> notes) async {
    await _disk.writeJson(_key, notes);
    return notes;
  }
}
