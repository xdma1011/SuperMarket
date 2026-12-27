import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import '../src/models.dart';
import '../src/printer.dart';
import '../src/receipt.dart';

/// إعدادات هالجهاز: الطابعة والدرج.
class SettingsScreen extends StatefulWidget {
  final CashierStore store;
  const SettingsScreen({super.key, required this.store});
  @override
  State<SettingsScreen> createState() => _SettingsScreenState();
}

class _SettingsScreenState extends State<SettingsScreen> {
  ReceiptPrinter get _printer => widget.store.printer;
  late PrinterKind _kind = _printer.settings.kind;
  late int _width = _printer.settings.width;
  late bool _drawer = _printer.settings.drawer;
  late final _host = TextEditingController(text: _printer.settings.host), _name = TextEditingController(text: _printer.settings.usbName);
  bool _busy = false;
  (String, BannerKind)? _message;

  @override
  void dispose() {
    _host.dispose();
    _name.dispose();
    super.dispose();
  }

  PrinterSettings get _edited {
    final parts = _host.text.trim().split(':');
    return PrinterSettings(kind: _kind, host: parts.first, port: parts.length > 1 ? int.tryParse(parts[1]) ?? 9100 : 9100, usbName: _name.text.trim(), width: _width, drawer: _drawer);
  }

  Future<void> _run(Future<(String, BannerKind)> Function() work) async {
    setState(() {
      _busy = true;
      _message = null;
    });
    try {
      _message = await work();
    } catch (e) {
      debugPrint('printer: $e');
      _message = ('ما زبطت. جرّب مرة تانية.', BannerKind.error);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _save() => _run(() async {
        if (_kind != PrinterKind.none && !_edited.ready) return (_kind == PrinterKind.network ? 'اكتب عنوان الطابعة على الشبكة.' : 'اكتب اسم الطابعة.', BannerKind.error);
        await _printer.save(_edited);
        return ('انحفظت إعدادات الطابعة على هالجهاز.', BannerKind.success);
      });

  Future<void> _test() => _run(() async {
        if (!_edited.ready) return ('كمّل بيانات الطابعة أول.', BannerKind.error);
        final p = Product.fromJson({'productId': 'x', 'name': 'صنف تجريبي بالعربي', 'sellingPrice': 1.25, 'isAvailableForSale': true, 'isBatchTracked': false});
        final u = ProductUnit.fromJson({'unitId': 'x', 'unitName': 'حبة', 'conversionFactorToBase': 1, 'isBaseUnit': true});
        final before = _printer.last;
        final failure = await _printer.print(
          Receipt(number: 'TEST', cashier: widget.store.api.session?.fullName ?? '', payment: 'فاتورة تجربة', at: widget.store.now(), shop: widget.store.shopName, cart: [CartLine(product: p, unit: u, quantity: Dec.parse('2'), catalogVersion: 0)]),
          openDrawer: true,
          using: _edited,
        );
        _printer.last = before;
        return failure == null ? ('انبعتت فاتورة التجربة للطابعة.', BannerKind.success) : (failure, BannerKind.error);
      });

  Future<void> _choose() async {
    final names = await ReceiptPrinter.names();
    if (!mounted) return;
    final name = await showDialog<String>(
        context: context,
        builder: (context) => SimpleDialog(title: Text(names.isEmpty ? 'ما في طابعات معرّفة بويندوز' : 'اختار الطابعة'), children: [
              for (final n in names) SimpleDialogOption(onPressed: () => Navigator.pop(context, n), padding: const EdgeInsets.symmetric(horizontal: 24, vertical: 14), child: Text(n)),
            ]));
    if (name != null) setState(() => _name.text = name);
  }

  @override
  Widget build(BuildContext context) => Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 640),
          child: ListView(padding: const EdgeInsets.all(16), children: [
            Panel(
              padding: const EdgeInsets.all(20),
              child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                const Row(children: [
                  IconTile(Icons.print_outlined),
                  SizedBox(width: 12),
                  Expanded(child: Text('طابعة الفواتير', style: TextStyle(fontSize: 18, fontWeight: FontWeight.w700))),
                ]),
                const SizedBox(height: 16),
                if (!ReceiptPrinter.supported)
                  const MessageBanner('المتصفح ما بيقدر يطبع على طابعة الفواتير. استعمل نسخة ويندوز أو تطبيق التلفون.', kind: BannerKind.warning)
                else ...[
                  Wrap(spacing: 8, runSpacing: 8, children: [
                    for (final (k, label) in [(PrinterKind.none, 'بلا طابعة'), (PrinterKind.network, 'شبكة'), if (ReceiptPrinter.usb) (PrinterKind.usb, 'USB')])
                      _chip(label, _kind == k, () => setState(() => _kind = k)),
                  ]),
                  if (_kind == PrinterKind.network) ...[
                    const SizedBox(height: 16),
                    TextField(
                        key: const Key('printerHost'),
                        controller: _host,
                        textDirection: TextDirection.ltr,
                        decoration: const InputDecoration(labelText: 'عنوان الطابعة', hintText: '192.168.1.50', hintTextDirection: TextDirection.ltr, prefixIcon: Icon(Icons.lan_outlined))),
                  ],
                  if (_kind == PrinterKind.usb) ...[
                    const SizedBox(height: 16),
                    TextField(controller: _name, decoration: InputDecoration(labelText: 'اسم الطابعة بويندوز', suffixIcon: IconButton(tooltip: 'اختار من القائمة', onPressed: _choose, icon: const Icon(Icons.list)))),
                  ],
                  if (_kind != PrinterKind.none) ...[
                    const SizedBox(height: 16),
                    const Text('عرض الورق'),
                    const SizedBox(height: 8),
                    Wrap(spacing: 8, children: [for (final (w, label) in const [(576, '80 ملم'), (384, '58 ملم')]) _chip(label, _width == w, () => setState(() => _width = w))]),
                    const SizedBox(height: 8),
                    SwitchListTile(
                        contentPadding: EdgeInsets.zero,
                        title: const Text('الدرج موصول بالطابعة'),
                        subtitle: const Text('بينفتح لحاله مع بيعة الكاش ومع "فتح الصندوق"'),
                        value: _drawer,
                        onChanged: (v) => setState(() => _drawer = v)),
                  ],
                  if (_message != null) ...[const SizedBox(height: 12), MessageBanner(_message!.$1, kind: _message!.$2)],
                  const SizedBox(height: 16),
                  Row(children: [
                    Expanded(child: FilledButton(key: const Key('savePrinter'), onPressed: _busy ? null : _save, child: const Text('احفظ'))),
                    if (_kind != PrinterKind.none) ...[const SizedBox(width: 8), Expanded(child: OutlinedButton(key: const Key('testPrinter'), onPressed: _busy ? null : _test, child: const Text('اطبع تجربة')))],
                  ]),
                ],
              ]),
            ),
          ]),
        ),
      );

  Widget _chip(String label, bool selected, VoidCallback onTap) => ChoiceChip(
      label: Text(label), selected: selected, labelStyle: TextStyle(fontFamily: 'packages/spkt_core/NotoSansArabic', color: selected ? Colors.white : AppColors.ink), onSelected: (_) => onTap());
}
