import 'package:flutter/material.dart';
import 'package:latlong2/latlong.dart';
import 'package:provider/provider.dart';
import '../../models/coupon.dart';
import '../../providers/auth_provider.dart';
import '../../providers/branch_provider.dart';
import '../../providers/cart_provider.dart';
import '../../services/coupon_service.dart';
import '../../services/order_service.dart';
import '../../theme/app_theme.dart';
import '../../utils/formatting.dart';
import '../../widgets/app_widgets.dart';
import 'location_picker_screen.dart';

/// بترجّع true (Navigator.pop) لما الطلب ينبعت.
class CheckoutScreen extends StatefulWidget {
  const CheckoutScreen({super.key});

  @override
  State<CheckoutScreen> createState() => _CheckoutScreenState();
}

class _CheckoutScreenState extends State<CheckoutScreen> {
  final _noteController = TextEditingController();
  final _couponController = TextEditingController();
  LatLng? _deliveryLocation;
  bool _placing = false;
  String? _error;

  // كوبون الخصم (29/9/2026): فحص قبل الطلب بس - الحجز الفعلي مع الطلب، والخصم النهائي على أسعار لحظة التسليم.
  CouponPreview? _couponPreview;
  String? _couponError;
  bool _checkingCoupon = false;

  @override
  void dispose() {
    _noteController.dispose();
    _couponController.dispose();
    super.dispose();
  }

  Future<void> _applyCoupon() async {
    final code = _couponController.text.trim();
    final customerId = context.read<AuthProvider>().customerId;
    final total = context.read<CartProvider>().estimatedTotal;
    if (code.isEmpty || customerId == null) return;

    setState(() {
      _checkingCoupon = true;
      _couponError = null;
    });
    CouponPreview? preview;
    String? error;
    try {
      preview = await CouponService.instance.preview(customerId: customerId, code: code, estimatedTotal: total);
    } catch (e) {
      error = errorText(e, 'تعذّر فحص الكود.');
    }
    if (!mounted) return;
    setState(() {
      _checkingCoupon = false;
      // غيّر الكود والفحص شغّال؟ النتيجة لكود قديم.
      if (_couponController.text.trim() != code) return;
      _couponPreview = preview;
      _couponError = error;
    });
  }

  Future<void> _pickLocation() async {
    final result = await Navigator.of(context).push<LatLng>(MaterialPageRoute(builder: (_) => LocationPickerScreen(initial: _deliveryLocation)));
    if (result != null && mounted) {
      setState(() => _deliveryLocation = result);
    }
  }

  String? _textOrNull(TextEditingController c) => c.text.trim().isEmpty ? null : c.text.trim();

  Future<void> _placeOrder() async {
    final branch = context.read<BranchProvider>();
    final cart = context.read<CartProvider>();
    final customerId = context.read<AuthProvider>().customerId;
    if (branch.branchId == null) {
      setState(() => _error = 'اختار الفرع أول.');
      return;
    }

    setState(() {
      _placing = true;
      _error = null;
    });

    try {
      await OrderService.instance.placeOrder(
        customerId: customerId,
        branchId: branch.branchId!,
        deliveryNote: _textOrNull(_noteController),
        deliveryLatitude: _deliveryLocation?.latitude,
        deliveryLongitude: _deliveryLocation?.longitude,
        items: cart.items,
        couponCode: _textOrNull(_couponController),
      );
      if (!mounted) {
        cart.clear();
        return;
      }
      setState(() => _placing = false);

      await showDialog<void>(
        context: context,
        barrierDismissible: false,
        builder: (dialog) => AlertDialog(
          icon: const Icon(Icons.check_circle, color: AppColors.green, size: 56),
          title: const Text('وصلنا طلبك', textAlign: TextAlign.center),
          content: const Text('الفرع رح يراجعه ويبلّش يجهّزه. بتقدر تتابع حالته من "طلباتي".', textAlign: TextAlign.center),
          actionsAlignment: MainAxisAlignment.center,
          actions: [FilledButton(onPressed: () => Navigator.of(dialog).pop(), child: const Text('تابع طلبي'))],
        ),
      );
      cart.clear(); // بعد الرسالة، عشان المبلغ ما يصير 0.000 وراها.
      if (mounted) Navigator.of(context).pop(true);
    } catch (e) {
      if (!mounted) return;
      setState(() {
        _error = errorText(e, 'تعذّر إرسال الطلب، حاول مجددًا.');
        _placing = false;
      });
    }
  }

  @override
  Widget build(BuildContext context) {
    final cart = context.watch<CartProvider>();
    final branchName = context.watch<BranchProvider>().branchName;
    final preview = _couponPreview;
    const heading = TextStyle(fontWeight: FontWeight.w700, fontSize: 16);

    return PopScope(
      canPop: !_placing,
      child: Scaffold(
        appBar: AppBar(title: const Text('تأكيد الطلب')),
        body: ContentWidth(
          child: ListView(
            padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
            children: [
              Panel(
                child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                  const Text('التوصيل', style: heading),
                  const SizedBox(height: 12),
                  OutlinedButton.icon(
                    icon: Icon(_deliveryLocation == null ? Icons.location_on_outlined : Icons.check_circle,
                        color: _deliveryLocation == null ? AppColors.accent : AppColors.green),
                    label: Text(_deliveryLocation == null ? 'حدد الموقع على الخريطة' : 'تم تحديد الموقع - تعديل', overflow: TextOverflow.ellipsis),
                    onPressed: _pickLocation,
                  ),
                  const SizedBox(height: 12),
                  TextField(
                    controller: _noteController,
                    maxLines: 2,
                    maxLength: 300,
                    decoration: const InputDecoration(hintText: 'العمارة، الطابق، أو أي ملاحظة (اختياري)', counterText: ''),
                  ),
                ]),
              ),
              const SizedBox(height: 12),
              Panel(
                child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                  const Text('كود خصم', style: heading),
                  const SizedBox(height: 12),
                  Row(children: [
                    Expanded(
                      child: TextField(
                        controller: _couponController,
                        textDirection: TextDirection.ltr,
                        textCapitalization: TextCapitalization.characters,
                        decoration: const InputDecoration(hintText: 'عندك كود؟ (اختياري)'),
                        onChanged: (_) {
                          if (preview != null || _couponError != null) {
                            setState(() {
                              _couponPreview = null;
                              _couponError = null;
                            });
                          }
                        },
                      ),
                    ),
                    const SizedBox(width: 8),
                    OutlinedButton(
                      onPressed: _checkingCoupon ? null : _applyCoupon,
                      child: _checkingCoupon ? const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2)) : const Text('طبّق'),
                    ),
                  ]),
                  if (_couponError != null) ...[const SizedBox(height: 10), ErrorBanner(_couponError!)],
                ]),
              ),
              const SizedBox(height: 12),
              Panel(
                child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                  const Text('الملخص', style: heading),
                  const SizedBox(height: 8),
                  if (branchName != null) AmountRow('الفرع', branchName),
                  AmountRow('عدد الأصناف', '${cart.itemCount}'),
                  AmountRow('المجموع', formatMoney(cart.estimatedTotal)),
                  if (preview != null) AmountRow('خصم ${preview.title}', '\u2066-${preview.estimatedDiscount.toStringAsFixed(3)}\u2069 د.أ', color: AppColors.green),
                  const Divider(height: 20),
                  AmountRow('الإجمالي التقديري', formatMoney(preview?.estimatedTotalAfterDiscount ?? cart.estimatedTotal), strong: true),
                  const Text('السعر النهائي بيتحدد لما الفرع يجهّز الطلب.', style: TextStyle(fontSize: 12.5, color: AppColors.ink2)),
                ]),
              ),
              if (_error != null) ...[const SizedBox(height: 12), ErrorBanner(_error!)],
              const SizedBox(height: 20),
              LoadingButton(label: 'أرسل الطلب', loading: _placing, onPressed: cart.isEmpty ? null : _placeOrder),
            ],
          ),
        ),
      ),
    );
  }
}
