import 'package:flutter/material.dart';
import '../models/product.dart';

/// شكل ملوّن لصنف بلا صورة: لون ثابت لنفس الصنف، وأيقونة من اسمه. أغلب الأصناف بتبلّش بلا صور، والمربع الرمادي كان يبيّن المتجر فاضي.
class ProductArt extends StatelessWidget {
  final Product product;
  const ProductArt({super.key, required this.product});

  static const _tones = [
    (Color(0xFFFDEBDD), Color(0xFFC96A3A)),
    (Color(0xFFE4F3E6), Color(0xFF3E8E53)),
    (Color(0xFFE5EEFA), Color(0xFF3F76B5)),
    (Color(0xFFFFF2D3), Color(0xFFB98412)),
    (Color(0xFFF6E6F1), Color(0xFFA8508A)),
    (Color(0xFFDFF3F1), Color(0xFF2C8C84)),
  ];

  /// الترتيب مهم: "شوكولاتة بالحليب" شوكولاتة مش حليب.
  static const _icons = [
    (['شوكولات', 'بسكويت', 'كيك', 'حلاوة', 'سكاكر'], Icons.cookie_outlined),
    (['بوظة', 'آيس كريم'], Icons.icecream_outlined),
    (['خبز', 'توست', 'كعك'], Icons.bakery_dining_outlined),
    (['بيض'], Icons.egg_outlined),
    (['ماء', 'مياه', 'مي '], Icons.water_drop_outlined),
    (['شاي', 'قهوة', 'نسكافيه'], Icons.coffee_outlined),
    (['كولا', 'عصير', 'بيبسي', 'مشروب', 'حليب'], Icons.local_drink_outlined),
    (['لبن', 'لبنة', 'جبنة', 'زبدة', 'كريمة'], Icons.breakfast_dining_outlined),
    (['رز', 'أرز', 'برغل', 'عدس', 'حمص', 'فول', 'فريكة'], Icons.rice_bowl_outlined),
    (['معكرونة', 'سباغيتي', 'نودلز', 'شعيرية'], Icons.ramen_dining_outlined),
    (['تونا', 'سردين', 'سمك'], Icons.set_meal_outlined),
    (['دجاج', 'لحم', 'مرتديلا', 'برغر'], Icons.kebab_dining_outlined),
    (['بندورة', 'خيار', 'تفاح', 'موز', 'بطاطا', 'بصل', 'ليمون طازج', 'خضار', 'فواكه'], Icons.eco_outlined),
    (['جلي', 'صابون', 'شامبو'], Icons.soap_outlined),
    (['غسيل', 'كلور', 'منظف', 'معطر'], Icons.cleaning_services_outlined),
    (['محارم', 'مناديل', 'فوط'], Icons.layers_outlined),
    (['زيت', 'سمنة', 'خل'], Icons.opacity),
    (['شيبس', 'مكسرات', 'بزر'], Icons.fastfood_outlined),
  ];

  static IconData iconFor(String name) {
    for (final (words, icon) in _icons) {
      if (words.any(name.contains)) return icon;
    }
    return Icons.shopping_basket_outlined;
  }

  @override
  Widget build(BuildContext context) {
    final (soft, strong) = _tones[product.id.codeUnits.fold(0, (a, b) => a + b) % _tones.length];
    return ColoredBox(
      color: soft,
      child: LayoutBuilder(
        builder: (context, box) {
          final side = box.biggest.shortestSide;
          return Stack(alignment: Alignment.center, clipBehavior: Clip.hardEdge, children: [
            PositionedDirectional(
                end: -side * .22, bottom: -side * .22, child: Container(width: side * .8, height: side * .8, decoration: BoxDecoration(color: strong.withAlpha(26), shape: BoxShape.circle))),
            Icon(iconFor(product.name), size: side * .46, color: strong),
          ]);
        },
      ),
    );
  }
}
