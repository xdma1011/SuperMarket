import 'package:flutter/material.dart';
import 'package:provider/provider.dart';
import '../config/api_config.dart';
import '../models/product.dart';
import '../providers/cart_provider.dart';
import '../theme/app_theme.dart';
import '../utils/formatting.dart';
import 'app_widgets.dart';

/// صورة الصنف: الرابط ممكن يكون نسبي (/uploads/...) فبينربط بعنوان السيرفر.
class ProductImage extends StatelessWidget {
  final Product product;
  const ProductImage({super.key, required this.product});

  @override
  Widget build(BuildContext context) {
    const placeholder = ColoredBox(
      color: AppColors.surface2,
      child: Center(child: Icon(Icons.shopping_basket_outlined, size: 40, color: Color(0xFFB9AD9B))),
    );
    final url = product.primaryImageUrl;
    if (url == null || url.trim().isEmpty) return placeholder;
    return Image.network(
      ApiConfig.absoluteUrl(url),
      fit: BoxFit.cover,
      semanticLabel: product.name,
      errorBuilder: (_, __, ___) => placeholder,
      loadingBuilder: (_, child, progress) => progress == null ? child : const ColoredBox(color: AppColors.surface2),
    );
  }
}

class PromotionBadge extends StatelessWidget {
  final String title;
  const PromotionBadge(this.title, {super.key});

  @override
  Widget build(BuildContext context) => Container(
        padding: const EdgeInsets.symmetric(horizontal: 9, vertical: 4),
        decoration: BoxDecoration(color: AppColors.green, borderRadius: BorderRadius.circular(8)),
        child: Text(title,
            maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(color: Colors.white, fontSize: 12, fontWeight: FontWeight.w700)),
      );
}

class ProductCard extends StatelessWidget {
  final Product product;
  const ProductCard({super.key, required this.product});

  @override
  Widget build(BuildContext context) {
    final quantity = context.select<CartProvider, double>((c) => c.quantityOf(product.id));

    return Card(
      clipBehavior: Clip.antiAlias,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Expanded(
            child: Stack(fit: StackFit.expand, children: [
              ProductImage(product: product),
              if (product.promotionTitle != null)
                Align(alignment: AlignmentDirectional.topStart, child: Padding(padding: const EdgeInsets.all(8), child: PromotionBadge(product.promotionTitle!))),
            ]),
          ),
          Padding(
            padding: const EdgeInsets.fromLTRB(12, 10, 12, 12),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(product.name,
                    maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 14.5)),
                const SizedBox(height: 4),
                Row(children: [
                  Flexible(
                    child: Text(formatMoney(product.price),
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                        style: const TextStyle(color: AppColors.accent, fontWeight: FontWeight.w700, fontSize: 15)),
                  ),
                  if (product.baseUnitName.isNotEmpty)
                    Flexible(
                      child: Text(' / ${product.baseUnitName}',
                          maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(color: AppColors.ink2, fontSize: 12.5)),
                    ),
                ]),
                const SizedBox(height: 10),
                SizedBox(
                  width: double.infinity,
                  height: 44,
                  child: quantity > 0
                      ? QuantityStepper(quantity: quantity, onChanged: (q) => context.read<CartProvider>().updateQuantity(product.id, q))
                      : FilledButton.icon(
                          style: FilledButton.styleFrom(
                              minimumSize: const Size(0, 44), padding: const EdgeInsets.symmetric(horizontal: 8), textStyle: const TextStyle(fontFamily: 'NotoSansArabic', fontSize: 14, fontWeight: FontWeight.w700)),
                          icon: const Icon(Icons.add_shopping_cart, size: 18),
                          label: const Text('أضف', overflow: TextOverflow.ellipsis),
                          onPressed: () => context.read<CartProvider>().add(product),
                        ),
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}
