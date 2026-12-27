import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../shop_clock.dart';

class DebtsPage extends StatefulWidget {
  final ApiClient api;
  const DebtsPage({super.key, required this.api});
  @override
  State<DebtsPage> createState() => _DebtsPageState();
}

class _DebtsPageState extends State<DebtsPage> {
  bool _suppliers = false;

  @override
  Widget build(BuildContext context) => Loader<List<dynamic>>(
        load: () => Future.wait<dynamic>([widget.api.get('/sales/customer-debts'), widget.api.get('/purchase-invoices/supplier-debts')]),
        builder: (context, d, _) {
          final rows = [
            for (final x in _suppliers ? d[1]['suppliers'] : d[0]['customers'])
              (_suppliers ? x['supplierName'] as String : x['customerName'] as String, x['unpaidInvoiceCount'] as int, Dec.json(x['remainingDebt']))
          ];
          final top = rows.fold(Dec.zero, (Dec m, r) => r.$3 > m ? r.$3 : m);
          final tone = _suppliers ? Tone.red : Tone.green;
          return page([
            Row(children: [
              Expanded(child: _total('إلنا على الزبائن', money(d[0], 'grandTotalDebt'), Icons.south_west, Tone.green, false)),
              const SizedBox(width: 10),
              Expanded(child: _total('علينا للموردين', money(d[1], 'grandTotalDebt'), Icons.north_east, Tone.red, true)),
            ]),
            SectionTitle(_suppliers ? 'الموردين' : 'الزبائن', trailing: Text('${rows.length}', style: const TextStyle(color: AppColors.ink2))),
            if (rows.isEmpty)
              Panel(child: Text(_suppliers ? 'ما علينا إشي للموردين.' : 'ما في زبون عليه دين.', textAlign: TextAlign.center))
            else
              Panel(
                padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 4),
                child: Column(children: [
                  for (final (i, (name, invoices, debt)) in rows.indexed) ...[
                    if (i > 0) const Divider(),
                    Padding(
                      padding: const EdgeInsets.symmetric(vertical: 12),
                      child: Row(children: [
                        Initial(name, tone: tone),
                        const SizedBox(width: 12),
                        Expanded(
                          child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                            Row(children: [
                              Expanded(child: Text(name, style: const TextStyle(fontWeight: FontWeight.w700))),
                              const SizedBox(width: 8),
                              Amount(debt.money),
                            ]),
                            Text('$invoices فاتورة مفتوحة', style: const TextStyle(fontSize: 12.5, color: AppColors.ink2)),
                            const SizedBox(height: 6),
                            RatioBar(drawRatio(debt, top), color: tone.color),
                          ]),
                        ),
                      ]),
                    ),
                  ],
                ]),
              ),
          ]);
        },
      );

  Widget _total(String label, String value, IconData icon, Tone tone, bool suppliers) {
    final selected = _suppliers == suppliers;
    return Semantics(
      selected: selected,
      child: Material(
        color: selected ? tone.soft : AppColors.surface,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(18), side: BorderSide(color: selected ? tone.color : AppColors.line, width: selected ? 1.6 : 1)),
        clipBehavior: Clip.antiAlias,
        child: InkWell(
          key: Key(suppliers ? 'suppliers' : 'customers'),
          onTap: () => setState(() => _suppliers = suppliers),
          child: Padding(
            padding: const EdgeInsets.all(14),
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Icon(icon, color: tone.color, size: 22),
              const SizedBox(height: 8),
              FittedBox(fit: BoxFit.scaleDown, child: Amount(value, color: tone.color, size: 20)),
              Text(label, style: const TextStyle(fontSize: 13, color: AppColors.ink2)),
            ]),
          ),
        ),
      ),
    );
  }
}
