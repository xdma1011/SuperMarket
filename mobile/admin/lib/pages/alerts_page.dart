import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import '../alert_watch.dart';
import '../shop_clock.dart';

class AlertsPage extends StatefulWidget {
  final ApiClient api;
  final ShopClock clock;
  final VoidCallback onReviewed;
  const AlertsPage({super.key, required this.api, required this.clock, required this.onReviewed});
  @override
  State<AlertsPage> createState() => _AlertsPageState();
}

class _AlertsPageState extends State<AlertsPage> {
  static const _kinds = {
    'Critical': ('خطير', 'unreadCritical', Tone.red, Icons.gpp_maybe_outlined),
    'Warning': ('مهم', 'unreadWarning', Tone.amber, Icons.error_outline),
    'Info': ('معلومة', 'unreadInfo', Tone.blue, Icons.info_outline),
  };
  String? _severity;

  /// كم واحد راجعنا من كل درجة بعد آخر تحميل: العدّاد فوق بينزل بلا ما القائمة ترمش.
  final _reviewed = <String, int>{};

  Future<List<dynamic>> _load() async {
    final d = await Future.wait<dynamic>([
      widget.api.get('/notifications/summary'),
      widget.api.get('/notifications', {'pageNumber': 1, 'pageSize': 50, if (_severity != null) 'severity': _severity}),
    ]);
    _reviewed.clear();
    AlertWatch.markSeen([for (final n in d[1]['items']) if (n['severity'] == 'Critical' && n['id'] != null) n['id'] as String]).catchError((Object e) => debugPrint('seen: $e'));
    return d;
  }

  Future<void> _review(Json alert) async {
    await widget.api.post('/notifications/${alert['id']}/read', null);
    alert['readAtUtc'] = widget.clock.nowUtc.toIso8601String();
    if (mounted) setState(() => _reviewed.update(alert['severity'], (n) => n + 1, ifAbsent: () => 1));
    widget.onReviewed();
  }

  @override
  Widget build(BuildContext context) => Loader<List<dynamic>>(
        key: ValueKey(_severity),
        load: _load,
        builder: (context, d, _) {
          final items = d[1]['items'] as List;
          return page([
            Row(children: [
              for (final (i, e) in _kinds.entries.indexed) ...[if (i > 0) const SizedBox(width: 8), Expanded(child: _filter(e.key, '${d[0][e.value.$2] - (_reviewed[e.key] ?? 0)}'))],
            ]),
            SectionTitle(_severity == null ? 'آخر التنبيهات' : 'تنبيهات: ${_kinds[_severity]!.$1}',
                trailing: _severity == null ? null : TextButton(onPressed: () => setState(() => _severity = null), child: const Text('اعرض الكل'))),
            if (items.isEmpty) const Panel(child: Text('ما في تنبيهات هون.', textAlign: TextAlign.center)),
            for (final n in items) _AlertCard(n, key: ValueKey(n['id'] ?? n), review: () => _review(n), kind: _kinds[n['severity']] ?? _kinds['Info']!, time: widget.clock.show(n['createdAtUtc'])),
          ]);
        },
      );

  Widget _filter(String severity, String count) {
    final (label, _, tone, icon) = _kinds[severity]!;
    final selected = _severity == severity;
    return Semantics(
      selected: selected,
      child: Material(
        color: selected ? tone.color : tone.soft,
        borderRadius: BorderRadius.circular(16),
        child: InkWell(
          key: Key('filter-$severity'),
          borderRadius: BorderRadius.circular(16),
          onTap: () => setState(() => _severity = selected ? null : severity),
          child: Padding(
            padding: const EdgeInsets.symmetric(vertical: 12, horizontal: 6),
            child: Column(children: [
              Icon(icon, color: selected ? Colors.white : tone.color),
              Text(count, style: TextStyle(fontSize: 20, height: 1.4, fontWeight: FontWeight.w700, color: selected ? Colors.white : tone.color)),
              Text(label, style: TextStyle(fontSize: 13, color: selected ? Colors.white : tone.color)),
            ]),
          ),
        ),
      ),
    );
  }
}

class _AlertCard extends StatefulWidget {
  final Json alert;
  final (String, String, Tone, IconData) kind;
  final String time;
  final Future<void> Function() review;
  const _AlertCard(this.alert, {super.key, required this.kind, required this.time, required this.review});
  @override
  State<_AlertCard> createState() => _AlertCardState();
}

class _AlertCardState extends State<_AlertCard> {
  bool _open = false, _busy = false;

  Future<void> _review() async {
    setState(() => _busy = true);
    try {
      await widget.review();
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(errorText(e))));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final (_, _, tone, icon) = widget.kind;
    final unread = widget.alert['readAtUtc'] == null;
    return Card(
      clipBehavior: Clip.antiAlias,
      child: InkWell(
        onTap: () => setState(() => _open = !_open),
        child: Padding(
          padding: const EdgeInsets.all(14),
          child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            IconTile(icon, tone: tone),
            const SizedBox(width: 12),
            Expanded(
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Expanded(child: Text(widget.alert['title'], style: TextStyle(fontWeight: unread ? FontWeight.w700 : FontWeight.w400))),
                  if (unread) Semantics(label: 'غير مقروء', child: Container(width: 9, height: 9, margin: const EdgeInsets.only(top: 8), decoration: BoxDecoration(color: tone.color, shape: BoxShape.circle))),
                ]),
                const SizedBox(height: 4),
                Text(widget.alert['message'], maxLines: _open ? null : 2, overflow: _open ? null : TextOverflow.ellipsis, style: const TextStyle(color: AppColors.ink2, height: 1.55)),
                const SizedBox(height: 6),
                Row(children: [
                  Expanded(child: Text(widget.time, style: const TextStyle(fontSize: 12.5, color: AppColors.ink2))),
                  if (unread)
                    TextButton(key: Key('review-${widget.alert['id']}'), onPressed: _busy ? null : _review, child: Text(_busy ? 'لحظة…' : 'راجعته ✓'))
                  else if (widget.alert['readByName'] != null)
                    Flexible(child: Text('راجعه ${widget.alert['readByName']}', overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 12.5, color: AppColors.ink2))),
                ]),
              ]),
            ),
          ]),
        ),
      ),
    );
  }
}
