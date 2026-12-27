import 'package:flutter/material.dart';
import 'package:provider/provider.dart';
import '../providers/cart_provider.dart';
import 'cart/cart_screen.dart';
import 'catalog/catalog_screen.dart';
import 'orders/orders_screen.dart';
import 'profile/profile_screen.dart';

/// الشاشة الأم: شريط سفلي (المتجر، السلة، طلباتي، حسابي). المتجر بيضل حي (مكان التصفّح والبحث ما بيضيعوا)،
/// والباقي بيتحمّل من جديد كل مرة بينفتح - فحالة الطلب دايمًا حديثة.
class HomeShell extends StatefulWidget {
  const HomeShell({super.key});

  static HomeShellState of(BuildContext context) => context.findAncestorStateOfType<HomeShellState>()!;

  @override
  State<HomeShell> createState() => HomeShellState();
}

class HomeShellState extends State<HomeShell> {
  int _index = 0;

  void goTo(int index) => setState(() => _index = index);
  void goToStore() => goTo(0);
  void goToCart() => goTo(1);
  void goToOrders() => goTo(2);

  @override
  Widget build(BuildContext context) {
    final cartCount = context.select<CartProvider, int>((c) => c.itemCount);

    return PopScope(
      canPop: _index == 0,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop) goToStore();
      },
      child: Scaffold(
        body: Stack(children: [
          Offstage(offstage: _index != 0, child: TickerMode(enabled: _index == 0, child: const CatalogScreen())),
          if (_index == 1) const CartScreen(),
          if (_index == 2) const OrdersScreen(),
          if (_index == 3) const ProfileScreen(),
        ]),
        bottomNavigationBar: NavigationBar(
          selectedIndex: _index,
          onDestinationSelected: goTo,
          destinations: [
            const NavigationDestination(icon: Icon(Icons.storefront_outlined), selectedIcon: Icon(Icons.storefront), label: 'المتجر'),
            NavigationDestination(
              icon: Badge(isLabelVisible: cartCount > 0, label: Text('$cartCount'), child: const Icon(Icons.shopping_cart_outlined)),
              selectedIcon: Badge(isLabelVisible: cartCount > 0, label: Text('$cartCount'), child: const Icon(Icons.shopping_cart)),
              label: 'السلة',
            ),
            const NavigationDestination(icon: Icon(Icons.receipt_long_outlined), selectedIcon: Icon(Icons.receipt_long), label: 'طلباتي'),
            const NavigationDestination(icon: Icon(Icons.person_outline), selectedIcon: Icon(Icons.person), label: 'حسابي'),
          ],
        ),
      ),
    );
  }
}
