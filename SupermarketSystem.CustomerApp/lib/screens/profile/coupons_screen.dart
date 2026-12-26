import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:intl/intl.dart' show DateFormat;
import 'package:provider/provider.dart';
import '../../models/coupon.dart';
import '../../providers/auth_provider.dart';
import '../../services/coupon_service.dart';
import '../../theme/app_theme.dart';
import '../../utils/formatting.dart';
import '../../widgets/app_widgets.dart';

/// كوبوناتي (29/9/2026): الكوبونات الشغّالة للزبون (المخصصة إله + العامة). الكود بيتنسخ بكبسة، وبينكتب وقت الطلب.
class CouponsScreen extends StatefulWidget {
  const CouponsScreen({super.key});

  @override
  State<CouponsScreen> createState() => _CouponsScreenState();
}

class _CouponsScreenState extends State<CouponsScreen> {
  List<CustomerCoupon>? _coupons;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final customerId = context.read<AuthProvider>().customerId;
    if (customerId == null) return;
    if (_error != null) setState(() => _error = null);

    try {
      final coupons = await CouponService.instance.getMyCoupons(customerId);
      if (mounted) setState(() => _coupons = coupons);
    } catch (e) {
      if (mounted) setState(() => _error = errorText(e, 'تعذّر تحميل الكوبونات.'));
    }
  }

  @override
  Widget build(BuildContext context) {
    final coupons = _coupons;
    return Scaffold(
      appBar: AppBar(title: const Text('كوبوناتي')),
      body: RefreshIndicator(
        onRefresh: _load,
        child: _error != null
            ? StateMessage.error(message: _error!, onRetry: _load)
            : coupons == null
                ? const Center(child: CircularProgressIndicator())
                : coupons.isEmpty
                    ? const StateMessage(
                        icon: Icons.local_offer_outlined, title: 'ما في كوبونات حاليًا', message: 'أول ما المحل يعمل عرض بيبين هون.')
                    : ContentWidth(
                        child: ListView.separated(
                          padding: const EdgeInsets.all(16),
                          itemCount: coupons.length,
                          separatorBuilder: (_, __) => const SizedBox(height: 10),
                          itemBuilder: (_, i) => _CouponCard(coupon: coupons[i]),
                        ),
                      ),
      ),
    );
  }
}

class _CouponCard extends StatelessWidget {
  final CustomerCoupon coupon;
  const _CouponCard({required this.coupon});

  Future<void> _copy(BuildContext context) async {
    final messenger = ScaffoldMessenger.of(context);
    await Clipboard.setData(ClipboardData(text: coupon.code));
    messenger.showSnackBar(SnackBar(content: Text('انتسخ الكود \u2066${coupon.code}\u2069 - الصقه وقت الطلب.')));
  }

  @override
  Widget build(BuildContext context) {
    final end = DateFormat('yyyy/MM/dd').format(coupon.endAtUtc.toLocal());
    return Panel(
      child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
          CircleAvatar(
              backgroundColor: AppColors.accentSoft,
              child: Icon(coupon.isPersonal ? Icons.card_giftcard : Icons.local_offer_outlined, color: AppColors.accent)),
          const SizedBox(width: 12),
          Expanded(
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text(coupon.title, style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
              const SizedBox(height: 2),
              Text(coupon.discountDescription, style: const TextStyle(color: AppColors.accent, fontWeight: FontWeight.w700)),
              const SizedBox(height: 4),
              Text(
                '${coupon.minOrderAmount > 0 ? 'على طلب ${formatMoney(coupon.minOrderAmount)} وأكتر · ' : ''}لحد \u2066$end\u2069',
                style: const TextStyle(color: AppColors.ink2, fontSize: 12.5),
              ),
            ]),
          ),
        ]),
        const SizedBox(height: 12),
        OutlinedButton.icon(
          style: OutlinedButton.styleFrom(minimumSize: const Size(0, 46), backgroundColor: AppColors.background),
          icon: const Icon(Icons.copy, size: 18),
          label: Text(coupon.code, textDirection: TextDirection.ltr, style: const TextStyle(letterSpacing: 1.2)),
          onPressed: () => _copy(context),
        ),
      ]),
    );
  }
}
