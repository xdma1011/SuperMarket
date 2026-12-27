import 'package:flutter/material.dart';
import '../models/order.dart';
import '../services/api_client.dart';
import '../theme/app_theme.dart';
import '../utils/formatting.dart';

/// رسالة عربية لأي خطأ - بلا نص تقني للزبون.
String errorText(Object? error, String fallback) => error is ApiException ? error.message : fallback;

/// محتوى بعرض مريح: على التابلت والمتصفح النماذج ما بتمتد لآخر الشاشة.
class ContentWidth extends StatelessWidget {
  final Widget child;
  final double maxWidth;
  const ContentWidth({super.key, required this.child, this.maxWidth = 640});

  @override
  Widget build(BuildContext context) => Align(
        alignment: Alignment.topCenter,
        child: ConstrainedBox(constraints: BoxConstraints(maxWidth: maxWidth), child: child),
      );
}

/// زر بيفرجي التحميل جوّاته بلا ما يتغيّر حجمه.
class LoadingButton extends StatelessWidget {
  final String label;
  final bool loading;
  final IconData? icon;
  final VoidCallback? onPressed;
  const LoadingButton({super.key, required this.label, required this.loading, required this.onPressed, this.icon});

  @override
  Widget build(BuildContext context) => SizedBox(
        width: double.infinity,
        child: FilledButton(
          onPressed: loading ? null : onPressed,
          child: loading
              ? const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.5))
              : Row(mainAxisAlignment: MainAxisAlignment.center, mainAxisSize: MainAxisSize.min, children: [
                  if (icon != null) ...[Icon(icon, size: 20), const SizedBox(width: 8)],
                  Flexible(child: Text(label, overflow: TextOverflow.ellipsis)),
                ]),
        ),
      );
}

/// شاشة فاضية أو خطأ: أيقونة، عنوان، شرح، وزر. جوّا ListView عشان السحب للتحديث يضل شغّال.
class StateMessage extends StatelessWidget {
  final IconData icon;
  final String title;
  final String? message;
  final String? actionLabel;
  final VoidCallback? onAction;
  const StateMessage({super.key, required this.icon, required this.title, this.message, this.actionLabel, this.onAction});

  factory StateMessage.error({Key? key, required String message, required VoidCallback onRetry}) => StateMessage(
      key: key, icon: Icons.cloud_off_outlined, title: 'ما زبطت معنا', message: message, actionLabel: 'جرّب مرة تانية', onAction: onRetry);

  @override
  Widget build(BuildContext context) => LayoutBuilder(
        builder: (context, box) => ListView(
          padding: EdgeInsets.fromLTRB(32, box.maxHeight > 420 ? box.maxHeight * .2 : 24, 32, 24),
          children: [
            Center(
              child: Container(
                width: 92,
                height: 92,
                decoration: const BoxDecoration(color: AppColors.accentSoft, shape: BoxShape.circle),
                child: Icon(icon, size: 42, color: AppColors.accent),
              ),
            ),
            const SizedBox(height: 20),
            Text(title, textAlign: TextAlign.center, style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700)),
            if (message != null) ...[
              const SizedBox(height: 8),
              Text(message!, textAlign: TextAlign.center, style: const TextStyle(color: AppColors.ink2, height: 1.6)),
            ],
            if (actionLabel != null) ...[
              const SizedBox(height: 24),
              Center(child: OutlinedButton(onPressed: onAction, child: Text(actionLabel!))),
            ],
          ],
        ),
      );
}

/// سطر خطأ ثابت الشكل تحت النماذج.
class ErrorBanner extends StatelessWidget {
  final String message;
  const ErrorBanner(this.message, {super.key});

  @override
  Widget build(BuildContext context) => Semantics(
        liveRegion: true,
        child: Container(
          width: double.infinity,
          padding: const EdgeInsets.all(12),
          decoration: BoxDecoration(color: AppColors.redSoft, borderRadius: BorderRadius.circular(12)),
          child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            const Icon(Icons.error_outline, color: AppColors.red, size: 20),
            const SizedBox(width: 8),
            Expanded(child: Text(message, style: const TextStyle(color: AppColors.red, height: 1.5))),
          ]),
        ),
      );
}

/// ناقص / كمية / زائد. عند 1 زر الناقص بيصير سلة حذف.
class QuantityStepper extends StatelessWidget {
  final double quantity;
  final ValueChanged<double> onChanged;
  static const _buttonSize = BoxConstraints.tightFor(width: 40, height: 44);
  static final _buttonStyle = IconButton.styleFrom(tapTargetSize: MaterialTapTargetSize.shrinkWrap);
  const QuantityStepper({super.key, required this.quantity, required this.onChanged});

  @override
  Widget build(BuildContext context) => Container(
        height: 44,
        decoration: BoxDecoration(color: AppColors.accentSoft, borderRadius: BorderRadius.circular(12)),
        child: Row(mainAxisAlignment: MainAxisAlignment.spaceBetween, mainAxisSize: MainAxisSize.min, children: [
          IconButton(
            tooltip: quantity > 1 ? 'نقّص' : 'شيل من السلة',
            color: AppColors.accent,
            iconSize: 20,
            padding: EdgeInsets.zero,
            constraints: _buttonSize,
            style: _buttonStyle,
            icon: Icon(quantity > 1 ? Icons.remove : Icons.delete_outline),
            onPressed: () => onChanged(quantity - 1),
          ),
          Flexible(
            child: Container(
              constraints: const BoxConstraints(minWidth: 24),
              child: Text(formatQuantity(quantity),
                maxLines: 1,
                overflow: TextOverflow.ellipsis,
                textAlign: TextAlign.center, style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16, color: AppColors.accent)),
            ),
          ),
          IconButton(
            tooltip: 'زيد',
            color: AppColors.accent,
            iconSize: 20,
            padding: EdgeInsets.zero,
            constraints: _buttonSize,
            style: _buttonStyle,
            icon: const Icon(Icons.add),
            onPressed: () => onChanged(quantity + 1),
          ),
        ]),
      );
}

class StatusChip extends StatelessWidget {
  final OrderStatus status;
  const StatusChip(this.status, {super.key});

  @override
  Widget build(BuildContext context) {
    final (color, soft) = switch (status) {
      OrderStatus.pending => (AppColors.amber, AppColors.amberSoft),
      OrderStatus.accepted => (AppColors.blue, AppColors.blueSoft),
      OrderStatus.completed => (AppColors.green, AppColors.greenSoft),
      OrderStatus.rejected => (AppColors.red, AppColors.redSoft),
    };
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 5),
      decoration: BoxDecoration(color: soft, borderRadius: BorderRadius.circular(9)),
      child: Text(orderStatusLabel(status), style: TextStyle(color: color, fontSize: 12.5, fontWeight: FontWeight.w700)),
    );
  }
}

/// سطر "اسم ........ قيمة" لملخص المبالغ.
class AmountRow extends StatelessWidget {
  final String label;
  final String value;
  final bool strong;
  final Color? color;
  const AmountRow(this.label, this.value, {super.key, this.strong = false, this.color});

  @override
  Widget build(BuildContext context) {
    final style = TextStyle(
        fontSize: strong ? 18 : 14.5, fontWeight: strong ? FontWeight.w700 : FontWeight.w400, color: color ?? (strong ? AppColors.ink : AppColors.ink2));
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 4),
      child: Row(mainAxisAlignment: MainAxisAlignment.spaceBetween, children: [
        Flexible(child: Text(label, style: style)),
        const SizedBox(width: 12),
        Flexible(child: Text(value, textAlign: TextAlign.end, style: style)),
      ]),
    );
  }
}

/// كرت أبيض بحشوة موحّدة.
class Panel extends StatelessWidget {
  final Widget child;
  final EdgeInsetsGeometry padding;
  const Panel({super.key, required this.child, this.padding = const EdgeInsets.all(16)});

  @override
  Widget build(BuildContext context) => Card(child: Padding(padding: padding, child: child));
}

/// نفس ContentWidth بس بارتفاع المحتوى (للشريط السفلي - Align العادي بياخد كل الارتفاع).
class ContentWidthRow extends StatelessWidget {
  final Widget child;
  const ContentWidthRow({super.key, required this.child});

  @override
  Widget build(BuildContext context) =>
      Align(heightFactor: 1, child: ConstrainedBox(constraints: const BoxConstraints(maxWidth: 608), child: child));
}

/// كرت بلون المحل المتدرّج: بانر العروض وبطاقة الزبون.
class BrandCard extends StatelessWidget {
  final Widget child;
  final VoidCallback? onTap;
  const BrandCard({super.key, required this.child, this.onTap});

  @override
  Widget build(BuildContext context) => DecoratedBox(
        decoration: BoxDecoration(
          gradient: const LinearGradient(begin: AlignmentDirectional.topStart, end: AlignmentDirectional.bottomEnd, colors: [Color(0xFFC25A2E), Color(0xFF8E3515)]),
          borderRadius: BorderRadius.circular(20),
          boxShadow: const [BoxShadow(color: Color(0x3D8E3515), blurRadius: 16, offset: Offset(0, 7))],
        ),
        child: Material(
          type: MaterialType.transparency,
          child: InkWell(
            borderRadius: BorderRadius.circular(20),
            onTap: onTap,
            child: Padding(padding: const EdgeInsets.all(18), child: DefaultTextStyle.merge(style: const TextStyle(color: Colors.white), child: child)),
          ),
        ),
      );
}
