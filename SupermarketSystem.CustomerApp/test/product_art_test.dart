import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:supermarket_customer_app/widgets/product_art.dart';

void main() {
  test('أيقونة الصنف من اسمه، والأول بالقائمة بيغلب', () {
    expect(ProductArt.iconFor('شوكولاتة بالحليب'), Icons.cookie_outlined);
    expect(ProductArt.iconFor('حليب طازج 1 لتر'), Icons.local_drink_outlined);
    expect(ProductArt.iconFor('مياه معدنية'), Icons.water_drop_outlined);
    expect(ProductArt.iconFor('صنف ما بنعرفه'), Icons.shopping_basket_outlined);
  });
}
