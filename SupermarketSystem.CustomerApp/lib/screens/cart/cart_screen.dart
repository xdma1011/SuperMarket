import 'package:flutter/material.dart';
import 'package:provider/provider.dart';
import '../../providers/cart_provider.dart';
import '../../theme/app_theme.dart';
import '../../utils/formatting.dart';
import '../../widgets/app_widgets.dart';
import '../../widgets/product_card.dart';
import '../home_shell.dart';
import 'checkout_screen.dart';

class CartScreen extends StatelessWidget {
  const CartScreen({super.key});

  Future<void> _checkout(BuildContext context) async {
    final shell = HomeShell.of(context);
    final placed = await Navigator.of(context).push<bool>(MaterialPageRoute(builder: (_) => const CheckoutScreen()));
    if (placed == true) shell.goToOrders();
  }

  Future<void> _confirmClear(BuildContext context) async {
    final cart = context.read<CartProvider>();
    final ok = await showDialog<bool>(
      context: context,
      builder: (dialog) => AlertDialog(
        title: const Text('تفضية السلة'),
        content: const Text('متأكد بدك تشيل كل الأصناف؟'),
        actions: [
          TextButton(onPressed: () => Navigator.of(dialog).pop(false), child: const Text('لا')),
          FilledButton(onPressed: () => Navigator.of(dialog).pop(true), child: const Text('فضّيها')),
        ],
      ),
    );
    if (ok == true) cart.clear();
  }

  @override
  Widget build(BuildContext context) {
    final cart = context.watch<CartProvider>();
    final items = cart.items;

    return Scaffold(
      appBar: AppBar(
        title: const Text('السلة'),
        actions: [
          if (items.isNotEmpty) IconButton(tooltip: 'تفضية السلة', icon: const Icon(Icons.delete_sweep_outlined), onPressed: () => _confirmClear(context)),
        ],
      ),
      body: items.isEmpty
          ? StateMessage(
              icon: Icons.shopping_cart_outlined,
              title: 'سلتك فاضية',
              message: 'ضيف أصناف من المتجر وبتلاقيها هون.',
              actionLabel: 'روح على المتجر',
              onAction: () => HomeShell.of(context).goToStore(),
            )
          : ContentWidth(
              child: ListView.separated(
                padding: const EdgeInsets.fromLTRB(16, 8, 16, 16),
                itemCount: items.length,
                separatorBuilder: (_, __) => const SizedBox(height: 10),
                itemBuilder: (context, index) {
                  final item = items[index];
                  return Panel(
                    padding: const EdgeInsets.all(12),
                    child: Row(children: [
                      ClipRRect(
                          borderRadius: BorderRadius.circular(12), child: SizedBox(width: 68, height: 68, child: ProductImage(product: item.product))),
                      const SizedBox(width: 12),
                      Expanded(
                        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                          Text(item.product.name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
                          const SizedBox(height: 2),
                          Text('${formatMoney(item.product.price)} / ${item.product.baseUnitName}',
                              style: const TextStyle(color: AppColors.ink2, fontSize: 12.5)),
                          if (item.product.promotionTitle != null) ...[const SizedBox(height: 4), PromotionBadge(item.product.promotionTitle!)],
                          const SizedBox(height: 4),
                          Text(formatMoney(item.estimatedLineTotal), style: const TextStyle(color: AppColors.accent, fontWeight: FontWeight.w700)),
                        ]),
                      ),
                      const SizedBox(width: 8),
                      QuantityStepper(quantity: item.quantity, onChanged: (q) => context.read<CartProvider>().updateQuantity(item.product.id, q)),
                    ]),
                  );
                },
              ),
            ),
      bottomNavigationBar: items.isEmpty
          ? null
          : Container(
              decoration: const BoxDecoration(color: AppColors.surface, border: Border(top: BorderSide(color: AppColors.line))),
              padding: const EdgeInsets.fromLTRB(16, 12, 16, 12),
              child: ContentWidthRow(
                child: Column(mainAxisSize: MainAxisSize.min, children: [
                  AmountRow('المجموع التقديري', formatMoney(cart.estimatedTotal), strong: true),
                  const Align(
                    alignment: AlignmentDirectional.centerStart,
                    child: Text('السعر النهائي بيتحدد لما الفرع يجهّز الطلب.', style: TextStyle(fontSize: 12.5, color: AppColors.ink2)),
                  ),
                  const SizedBox(height: 12),
                  LoadingButton(label: 'كمّل الطلب', loading: false, onPressed: () => _checkout(context)),
                ]),
              ),
            ),
    );
  }
}

/// نفس ContentWidth بس بارتفاع المحتوى (للشريط السفلي - Align العادي بياخد كل الارتفاع).
class ContentWidthRow extends StatelessWidget {
  final Widget child;
  const ContentWidthRow({super.key, required this.child});

  @override
  Widget build(BuildContext context) =>
      Align(heightFactor: 1, child: ConstrainedBox(constraints: const BoxConstraints(maxWidth: 608), child: child));
}
