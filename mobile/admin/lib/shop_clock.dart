import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

typedef Json = Map<String, dynamic>;

/// يوم المحل وشهره من توقيت المحل بالسيرفر، مش من ساعة التلفون.
class ShopClock {
  final DateTime localNow;
  final Duration offset;
  ShopClock.fromJson(Json j)
      : localNow = DateTime.parse('${(j['localNow'] as String).split('Z').first}Z'),
        offset = Duration(minutes: j['currentOffsetMinutes']);
  DateTime get nowUtc => localNow.subtract(offset);
  DateTime get todayStartUtc => DateTime.utc(localNow.year, localNow.month, localNow.day).subtract(offset);
  DateTime get monthStartUtc => DateTime.utc(localNow.year, localNow.month).subtract(offset);

  /// اليوم ومبارح بالاسم، والأقدم بتاريخه.
  String show(String utc) {
    final t = DateTime.parse('${utc.split('Z').first}Z').add(offset), text = t.toString();
    final days = DateTime.utc(localNow.year, localNow.month, localNow.day).difference(DateTime.utc(t.year, t.month, t.day)).inDays;
    return switch (days) { 0 => 'اليوم ${text.substring(11, 16)}', 1 => 'مبارح ${text.substring(11, 16)}', _ => text.substring(0, 16) };
  }
}

String money(Json j, String key) => Dec.json(j[key]).money;
Color signed(Object? v) => Dec.json(v).isNegative ? AppColors.red : AppColors.green;
List<Color> heroFor(Object? v) => Dec.json(v).isNegative ? HeroCard.bad : HeroCard.good;

Widget page(List<Widget> children) => ListView(
    physics: const AlwaysScrollableScrollPhysics(),
    padding: const EdgeInsets.fromLTRB(16, 12, 16, 24),
    children: [for (final c in children) Padding(padding: const EdgeInsets.only(bottom: 12), child: c)]);

/// مبلغ بإشارته ولونه، يسار-يمين.
class Amount extends StatelessWidget {
  final String text;
  final Color? color;
  final double size;
  const Amount(this.text, {super.key, this.color, this.size = 15});
  @override
  Widget build(BuildContext context) =>
      Text(text, textDirection: TextDirection.ltr, style: TextStyle(fontSize: size, fontWeight: FontWeight.w700, color: color ?? AppColors.ink));
}
