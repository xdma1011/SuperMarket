import 'package:flutter/material.dart';
import 'package:intl/intl.dart' show DateFormat;
import 'package:provider/provider.dart';
import '../../models/order.dart';
import '../../providers/auth_provider.dart';
import '../../services/order_service.dart';
import '../../theme/app_theme.dart';
import '../../utils/formatting.dart';
import '../../widgets/app_widgets.dart';
import '../home_shell.dart';
import 'order_detail_screen.dart';

class OrdersScreen extends StatefulWidget {
  const OrdersScreen({super.key});

  @override
  State<OrdersScreen> createState() => _OrdersScreenState();
}

class _OrdersScreenState extends State<OrdersScreen> {
  final _scrollController = ScrollController();
  final List<OrderListItem> _orders = [];
  int _nextPage = 1;
  int _totalPages = 1;
  bool _loading = true;
  String? _error;

  @override
  void initState() {
    super.initState();
    _scrollController.addListener(() {
      if (_scrollController.position.pixels >= _scrollController.position.maxScrollExtent - 200 && !_loading && _error == null && _nextPage <= _totalPages) {
        _load();
      }
    });
    _load(reset: true);
  }

  @override
  void dispose() {
    _scrollController.dispose();
    super.dispose();
  }

  Future<void> _load({bool reset = false}) async {
    final customerId = context.read<AuthProvider>().customerId;
    if (customerId == null) return;
    if (reset) _nextPage = 1;
    setState(() {
      _loading = true;
      _error = null;
    });
    try {
      final page = await OrderService.instance.getCustomerOrders(customerId, pageNumber: _nextPage);
      if (!mounted) return;
      setState(() {
        if (reset) _orders.clear();
        _orders.addAll(page.items);
        _totalPages = page.totalPages;
        _nextPage++;
        _loading = false;
      });
    } catch (e) {
      if (!mounted) return;
      setState(() {
        _error = errorText(e, 'تعذّر تحميل الطلبات.');
        _loading = false;
      });
    }
  }

  Future<void> _open(OrderListItem order) async {
    await Navigator.of(context).push(MaterialPageRoute(builder: (_) => OrderDetailScreen(orderId: order.id)));
    if (mounted) _load(reset: true);
  }

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: const Text('طلباتي')),
        body: RefreshIndicator(onRefresh: () => _load(reset: true), child: _buildBody()),
      );

  Widget _buildBody() {
    if (_orders.isEmpty) {
      if (_loading) return const Center(child: CircularProgressIndicator());
      if (_error != null) return StateMessage.error(message: _error!, onRetry: () => _load(reset: true));
      return StateMessage(
        icon: Icons.receipt_long_outlined,
        title: 'ما طلبت لسه',
        message: 'أول طلب بتبعته بيبين هون وبتتابع حالته.',
        actionLabel: 'ابدأ التسوّق',
        onAction: () => HomeShell.of(context).goToStore(),
      );
    }

    return ContentWidth(
      child: ListView.separated(
        controller: _scrollController,
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
        itemCount: _orders.length + 1,
        separatorBuilder: (_, __) => const SizedBox(height: 10),
        itemBuilder: (context, index) {
          if (index == _orders.length) {
            if (_error != null) return Center(child: TextButton(onPressed: _load, child: Text('$_error جرّب مرة تانية')));
            return _loading ? const Center(child: Padding(padding: EdgeInsets.all(12), child: CircularProgressIndicator())) : const SizedBox.shrink();
          }
          final order = _orders[index];
          return Card(
            clipBehavior: Clip.antiAlias,
            child: InkWell(
              onTap: () => _open(order),
              child: Padding(
                padding: const EdgeInsets.all(16),
                child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                  Wrap(alignment: WrapAlignment.spaceBetween, crossAxisAlignment: WrapCrossAlignment.center, runSpacing: 6, children: [
                    StatusChip(order.status),
                    Text(DateFormat('yyyy/MM/dd  HH:mm').format(order.createdAtUtc.toLocal()),
                        textDirection: TextDirection.ltr, style: const TextStyle(color: AppColors.ink2, fontSize: 12.5)),
                  ]),
                  const SizedBox(height: 14),
                  Row(children: [
                    Expanded(child: Text('عدد الأصناف: ${order.itemsCount}', style: const TextStyle(color: AppColors.ink2))),
                    Text(formatMoney(order.estimatedTotal), style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                    const SizedBox(width: 8),
                    const Icon(Icons.arrow_forward_ios, size: 14, color: AppColors.ink2),
                  ]),
                ]),
              ),
            ),
          );
        },
      ),
    );
  }
}
