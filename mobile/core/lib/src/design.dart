import 'package:flutter/material.dart';

import 'app_theme.dart';
import 'dec.dart';

const _months = ['كانون الثاني', 'شباط', 'آذار', 'نيسان', 'أيار', 'حزيران', 'تموز', 'آب', 'أيلول', 'تشرين الأول', 'تشرين الثاني', 'كانون الأول'];
const _days = ['الإثنين', 'الثلاثاء', 'الأربعاء', 'الخميس', 'الجمعة', 'السبت', 'الأحد'];
String monthName(int month) => _months[month - 1];
String dayName(DateTime day) => _days[day.weekday - 1];

/// نسبة للرسم بس (طول شريط أو عمود). double هون مسموح لأنه ولا مبلغ بينحسب منه.
double drawRatio(Dec part, Dec whole) => whole.isPositive && part.isPositive ? (part.toJson() / whole.toJson()).clamp(0, 1).toDouble() : 0;

/// الكرت الرئيسي بكل شاشة: رقم واحد كبير على خلفية طوبية.
class HeroCard extends StatelessWidget {
  final String label, value;
  final String? unit;
  final Widget? badge, footer;
  final List<Color> colors;
  static const brand = [Color(0xFFC25A2E), Color(0xFF8E3515)];
  static const good = [Color(0xFF1C8C48), Color(0xFF0F5F30)];
  static const bad = [Color(0xFFC0392B), Color(0xFF861C14)];
  const HeroCard({super.key, required this.label, required this.value, this.unit = 'د.أ', this.badge, this.footer, this.colors = brand});

  @override
  Widget build(BuildContext context) => Container(
        width: double.infinity,
        padding: const EdgeInsets.all(20),
        decoration: BoxDecoration(
          gradient: LinearGradient(begin: AlignmentDirectional.topStart, end: AlignmentDirectional.bottomEnd, colors: colors),
          borderRadius: BorderRadius.circular(22),
          boxShadow: [BoxShadow(color: colors.last.withAlpha(60), blurRadius: 18, offset: const Offset(0, 8))],
        ),
        child: DefaultTextStyle.merge(
          style: const TextStyle(color: Colors.white),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Wrap(spacing: 8, runSpacing: 6, crossAxisAlignment: WrapCrossAlignment.center, children: [
              Text(label, style: const TextStyle(fontSize: 14.5)),
              if (badge != null) badge!,
            ]),
            const SizedBox(height: 6),
            // الرقم الكبير بيصغر لحاله بدل ما ينقص: مبلغ مقصوص أخطر من مبلغ صغير.
            FittedBox(
              fit: BoxFit.scaleDown,
              alignment: AlignmentDirectional.centerStart,
              child: Row(crossAxisAlignment: CrossAxisAlignment.baseline, textBaseline: TextBaseline.alphabetic, children: [
                Text(value, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 36, height: 1.25, fontWeight: FontWeight.w700)),
                if (unit != null) ...[const SizedBox(width: 6), Text(unit!, style: const TextStyle(fontSize: 15))],
              ]),
            ),
            if (footer != null) ...[const SizedBox(height: 14), footer!],
          ]),
        ),
      );
}

/// رقمين أو تلاتة صغار تحت الرقم الكبير بالـHeroCard.
class HeroFacts extends StatelessWidget {
  final List<(String, String)> facts;
  const HeroFacts(this.facts, {super.key});

  @override
  Widget build(BuildContext context) => Container(
        padding: const EdgeInsets.symmetric(vertical: 10, horizontal: 6),
        decoration: BoxDecoration(color: Colors.white.withAlpha(34), borderRadius: BorderRadius.circular(14)),
        child: Row(children: [
          for (final (label, value) in facts)
            Expanded(
              child: Column(children: [
                Padding(
                  padding: const EdgeInsets.symmetric(horizontal: 4),
                  child: FittedBox(fit: BoxFit.scaleDown, child: Text(value, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700))),
                ),
                Text(label, textAlign: TextAlign.center, style: const TextStyle(fontSize: 12.5)),
              ]),
            ),
        ]),
      );
}

enum Tone {
  accent(AppColors.accent, AppColors.accentSoft),
  green(AppColors.green, AppColors.greenSoft),
  red(AppColors.red, AppColors.redSoft),
  amber(AppColors.amber, AppColors.amberSoft),
  blue(AppColors.blue, AppColors.blueSoft),
  plain(AppColors.ink2, AppColors.surface2);

  final Color color, soft;
  const Tone(this.color, this.soft);
}

/// كلمة ملوّنة قصيرة: عجز، زيادة، موقوف، متصل...
class Pill extends StatelessWidget {
  final String text;
  final Tone tone;
  final IconData? icon;
  final bool ltr;
  const Pill(this.text, {super.key, this.tone = Tone.plain, this.icon, this.ltr = false});

  @override
  Widget build(BuildContext context) => Container(
        padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 4),
        decoration: BoxDecoration(color: tone.soft, borderRadius: BorderRadius.circular(20)),
        child: Row(mainAxisSize: MainAxisSize.min, children: [
          if (icon != null) ...[Icon(icon, size: 14, color: tone.color), const SizedBox(width: 4)],
          Flexible(
              child: Text(text,
                  textDirection: ltr ? TextDirection.ltr : null,
                  overflow: TextOverflow.ellipsis,
                  style: TextStyle(fontSize: 12.5, fontWeight: FontWeight.w700, color: tone.color))),
        ]),
      );
}

/// مربع أيقونة بلون هادي.
class IconTile extends StatelessWidget {
  final IconData icon;
  final Tone tone;
  final double size;
  const IconTile(this.icon, {super.key, this.tone = Tone.accent, this.size = 42});

  @override
  Widget build(BuildContext context) => Container(
      width: size,
      height: size,
      decoration: BoxDecoration(color: tone.soft, borderRadius: BorderRadius.circular(size * .32)),
      child: Icon(icon, size: size * .52, color: tone.color));
}

/// أول حرف من الاسم بدائرة - شريك، زبون، مورد.
class Initial extends StatelessWidget {
  final String name;
  final Tone tone;
  const Initial(this.name, {super.key, this.tone = Tone.accent});

  @override
  Widget build(BuildContext context) => ExcludeSemantics(
        child: CircleAvatar(
            radius: 21,
            backgroundColor: tone.soft,
            child: Text(name.trim().isEmpty ? '؟' : name.trim().characters.first,
                textScaler: TextScaler.noScaling, style: TextStyle(fontSize: 18, fontWeight: FontWeight.w700, color: tone.color))),
      );
}

class SectionTitle extends StatelessWidget {
  final String text;
  final Widget? trailing;
  const SectionTitle(this.text, {super.key, this.trailing});

  @override
  Widget build(BuildContext context) => Padding(
        padding: const EdgeInsets.fromLTRB(4, 8, 4, 0),
        child: Row(children: [
          Expanded(child: Text(text, style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w700))),
          if (trailing != null) trailing!,
        ]),
      );
}

/// شريط نسبة رفيع.
class RatioBar extends StatelessWidget {
  final double ratio;
  final Color color;
  const RatioBar(this.ratio, {super.key, this.color = AppColors.accent});

  @override
  Widget build(BuildContext context) => ExcludeSemantics(
        child: ClipRRect(
          borderRadius: BorderRadius.circular(4),
          child: SizedBox(
            height: 6,
            child: Stack(fit: StackFit.expand, children: [
              const ColoredBox(color: AppColors.surface2),
              FractionallySizedBox(alignment: AlignmentDirectional.centerStart, widthFactor: ratio.clamp(0, 1).toDouble(), child: ColoredBox(color: color)),
            ]),
          ),
        ),
      );
}

/// أعمدة آخر كم يوم. كبسة على عمود بتبيّن مبلغه.
class DayBars extends StatefulWidget {
  final List<(DateTime, Dec)> days;
  const DayBars(this.days, {super.key});
  @override
  State<DayBars> createState() => _DayBarsState();
}

class _DayBarsState extends State<DayBars> {
  late int _selected = widget.days.length - 1;

  @override
  Widget build(BuildContext context) {
    final days = widget.days;
    final top = days.fold(Dec.zero, (Dec m, d) => d.$2 > m ? d.$2 : m);
    final (day, amount) = days[_selected];
    return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
      Row(children: [
        Expanded(child: Text('${dayName(day)} ${day.day} ${monthName(day.month)}', style: const TextStyle(color: AppColors.ink2))),
        Text(amount.money, textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700)),
      ]),
      const SizedBox(height: 14),
      SizedBox(
        height: 132,
        child: Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          for (final (i, (d, value)) in days.indexed)
            Expanded(
              child: Semantics(
                button: true,
                selected: i == _selected,
                label: '${dayName(d)}: ${value.money}',
                excludeSemantics: true,
                child: InkWell(
                  key: Key('day-$i'),
                  borderRadius: BorderRadius.circular(10),
                  onTap: () => setState(() => _selected = i),
                  child: Column(children: [
                    Expanded(
                      child: Align(
                        alignment: Alignment.bottomCenter,
                        child: LayoutBuilder(
                          builder: (context, box) => AnimatedContainer(
                            duration: const Duration(milliseconds: 250),
                            curve: Curves.easeOut,
                            width: (box.maxWidth * .56).clamp(10, 40),
                            height: 5 + (box.maxHeight - 5) * drawRatio(value, top),
                            decoration: BoxDecoration(
                                color: i == _selected ? AppColors.accent : const Color(0xFFEBC9B8), borderRadius: const BorderRadius.vertical(top: Radius.circular(8), bottom: Radius.circular(3))),
                          ),
                        ),
                      ),
                    ),
                    const SizedBox(height: 6),
                    // "الإثنين" ما بتوسع تحت العمود على تلفون صغير.
                    FittedBox(
                        fit: BoxFit.scaleDown,
                        child: Text(dayName(d).replaceFirst('ال', ''),
                            style: TextStyle(fontSize: 12, fontWeight: i == _selected ? FontWeight.w700 : FontWeight.w400, color: i == _selected ? AppColors.accent : AppColors.ink2))),
                  ]),
                ),
              ),
            ),
        ]),
      ),
    ]);
  }
}

/// اختصار الكيبورد مكتوب جنب الزر (شاشات الكمبيوتر).
class KeyHint extends StatelessWidget {
  final String text;
  final Color? color;
  const KeyHint(this.text, {super.key, this.color});

  @override
  Widget build(BuildContext context) => ExcludeSemantics(
        child: Container(
          padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 1),
          decoration: BoxDecoration(borderRadius: BorderRadius.circular(5), border: Border.all(color: (color ?? AppColors.ink2).withAlpha(110))),
          child: Text(text, textDirection: TextDirection.ltr, textScaler: TextScaler.noScaling, style: TextStyle(fontSize: 11, height: 1.5, fontWeight: FontWeight.w700, color: color ?? AppColors.ink2)),
        ),
      );
}

/// سؤال نعم/لا. إغلاق الحوار = لا.
Future<bool> askYesNo(BuildContext context, {required String title, String? body, required String yes, String no = 'إلغاء', Key? yesKey}) async =>
    await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: Text(title),
        content: body == null ? null : Text(body, style: const TextStyle(height: 1.6)),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: Text(no)),
          // بلا autofocus عمدًا: Enter من قارئ الباركود ما لازم تأكّد إلغاء أو حذف.
          FilledButton(key: yesKey, onPressed: () => Navigator.pop(context, true), child: Text(yes)),
        ],
      ),
    ) ??
    false;
