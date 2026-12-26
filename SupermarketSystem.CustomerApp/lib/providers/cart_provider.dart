import 'package:flutter/foundation.dart';
import '../models/cart_item.dart';
import '../models/product.dart';
import '../utils/formatting.dart';

class CartProvider extends ChangeNotifier {
  final Map<String, CartItem> _items = {};

  List<CartItem> get items => _items.values.toList();
  double quantityOf(String productId) => _items[productId]?.quantity ?? 0;
  int get itemCount => _items.length;
  double get estimatedTotal => roundMoney(_items.values.fold(0, (sum, item) => sum + item.estimatedLineTotal));
  bool get isEmpty => _items.isEmpty;

  void add(Product product, {double quantity = 1}) {
    if (_items.containsKey(product.id)) {
      _items[product.id]!.quantity += quantity;
    } else {
      _items[product.id] = CartItem(product: product, quantity: quantity);
    }
    notifyListeners();
  }

  void updateQuantity(String productId, double quantity) {
    if (quantity <= 0) {
      remove(productId);
      return;
    }
    _items[productId]?.quantity = quantity;
    notifyListeners();
  }

  void remove(String productId) {
    _items.remove(productId);
    notifyListeners();
  }

  void clear() {
    _items.clear();
    notifyListeners();
  }
}
