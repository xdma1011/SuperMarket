import 'package:flutter/material.dart';
import 'package:provider/provider.dart';
import 'package:qr_flutter/qr_flutter.dart';
import '../../providers/auth_provider.dart';
import '../../providers/branch_provider.dart';
import '../../providers/cart_provider.dart';
import '../../services/customer_service.dart';
import '../../theme/app_theme.dart';
import '../../widgets/app_widgets.dart';
import '../auth/branch_select_screen.dart';
import '../auth/phone_entry_screen.dart';
import 'complaint_screen.dart';
import 'coupons_screen.dart';

class ProfileScreen extends StatefulWidget {
  const ProfileScreen({super.key});

  @override
  State<ProfileScreen> createState() => _ProfileScreenState();
}

class _ProfileScreenState extends State<ProfileScreen> {
  String? _qrToken;
  int? _loyaltyBalance;
  bool _loading = true;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final customerId = context.read<AuthProvider>().customerId;
    if (customerId == null) return;
    setState(() {
      _loading = true;
      _error = null;
    });

    try {
      final (qr, balance) =
          await (CustomerService.instance.getQrToken(customerId), CustomerService.instance.getLoyaltyBalance(customerId)).wait;
      if (!mounted) return;
      setState(() {
        _qrToken = qr;
        _loyaltyBalance = balance;
        _loading = false;
      });
    } catch (_) {
      if (!mounted) return;
      setState(() {
        _error = 'ما قدرنا نجيب رمزك ونقاطك.';
        _loading = false;
      });
    }
  }

  Future<void> _logout() async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (dialog) => AlertDialog(
        title: const Text('تسجيل الخروج'),
        content: const Text('بدك تطلع من حسابك على هالجهاز؟'),
        actions: [
          TextButton(onPressed: () => Navigator.of(dialog).pop(false), child: const Text('لا')),
          FilledButton(onPressed: () => Navigator.of(dialog).pop(true), child: const Text('اطلع')),
        ],
      ),
    );
    if (ok != true || !mounted) return;
    context.read<CartProvider>().clear(); // جهاز مشترك: الزبون اللي بعده ما بيشوف سلة غيره.
    await context.read<AuthProvider>().logout();
    if (!mounted) return;
    Navigator.of(context).pushAndRemoveUntil(MaterialPageRoute(builder: (_) => const PhoneEntryScreen()), (route) => false);
  }

  void _push(Widget screen) => Navigator.of(context).push(MaterialPageRoute(builder: (_) => screen));

  @override
  Widget build(BuildContext context) {
    final phone = context.watch<AuthProvider>().phone;
    final branchName = context.watch<BranchProvider>().branchName;

    return Scaffold(
      appBar: AppBar(title: const Text('حسابي')),
      body: RefreshIndicator(
        onRefresh: _load,
        child: ContentWidth(
          child: ListView(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
            children: [
              BrandCard(
                child: Row(children: [
                  const CircleAvatar(radius: 26, backgroundColor: Color(0x2EFFFFFF), child: Icon(Icons.person, color: Colors.white, size: 28)),
                  const SizedBox(width: 14),
                  Expanded(
                    child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                      const Text('رقمك', style: TextStyle(fontSize: 12.5)),
                      FittedBox(
                          fit: BoxFit.scaleDown, child: Text(phone ?? '-', textDirection: TextDirection.ltr, style: const TextStyle(fontSize: 19, fontWeight: FontWeight.w700))),
                    ]),
                  ),
                  if (_loyaltyBalance != null) ...[
                    const SizedBox(width: 10),
                    Container(
                      padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 6),
                      decoration: BoxDecoration(color: Colors.white.withAlpha(40), borderRadius: BorderRadius.circular(14)),
                      child: Column(children: [
                        Text('$_loyaltyBalance', style: const TextStyle(fontSize: 22, height: 1.3, fontWeight: FontWeight.w700)),
                        const Text('نقاطك', style: TextStyle(fontSize: 12.5)),
                      ]),
                    ),
                  ],
                ]),
              ),
              const SizedBox(height: 12),
              Panel(
                child: _qrToken != null
                    ? Column(children: [
                        const Text('فرجي هالرمز للكاشير', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                        const SizedBox(height: 4),
                        const Text('بيعرفك وبيضيف النقاط لحسابك.', style: TextStyle(color: AppColors.ink2)),
                        const SizedBox(height: 12),
                        Semantics(label: 'رمز هويتك للكاشير', image: true, child: QrImageView(data: _qrToken!, size: 200)),
                      ])
                    : SizedBox(
                        height: 120,
                        child: Center(
                          child: _loading
                              ? const CircularProgressIndicator()
                              : Column(mainAxisSize: MainAxisSize.min, children: [
                                  Text(_error ?? '', style: const TextStyle(color: AppColors.ink2)),
                                  TextButton(onPressed: _load, child: const Text('جرّب مرة تانية')),
                                ]),
                        ),
                      ),
              ),
              const SizedBox(height: 12),
              Card(
                clipBehavior: Clip.antiAlias,
                child: Column(children: [
                  _MenuRow(icon: Icons.storefront_outlined, title: 'الفرع', value: branchName, onTap: () => _push(const BranchSelectScreen())),
                  const Divider(),
                  _MenuRow(icon: Icons.local_offer_outlined, title: 'كوبوناتي', onTap: () => _push(const CouponsScreen())),
                  const Divider(),
                  _MenuRow(icon: Icons.support_agent, title: 'تقديم شكوى', onTap: () => _push(const ComplaintScreen())),
                ]),
              ),
              const SizedBox(height: 12),
              TextButton.icon(
                style: TextButton.styleFrom(foregroundColor: AppColors.red, minimumSize: const Size(0, 48)),
                icon: const Icon(Icons.logout),
                label: const Text('تسجيل الخروج'),
                onPressed: _logout,
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _MenuRow extends StatelessWidget {
  final IconData icon;
  final String title;
  final String? value;
  final VoidCallback onTap;
  const _MenuRow({required this.icon, required this.title, required this.onTap, this.value});

  @override
  Widget build(BuildContext context) => ListTile(
        leading: Icon(icon, color: AppColors.accent),
        title: Text(title),
        trailing: Row(mainAxisSize: MainAxisSize.min, children: [
          if (value != null)
            ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 160),
              child: Text(value!, overflow: TextOverflow.ellipsis, style: const TextStyle(color: AppColors.ink2, fontSize: 14)),
            ),
          const SizedBox(width: 8),
          const Icon(Icons.arrow_forward_ios, size: 14, color: AppColors.ink2),
        ]),
        onTap: onTap,
      );
}
