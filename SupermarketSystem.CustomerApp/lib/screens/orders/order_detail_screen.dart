import 'package:flutter/material.dart';
import 'package:intl/intl.dart' show DateFormat;
import '../../models/order.dart';
import '../../services/order_service.dart';
import '../../theme/app_theme.dart';
import '../../utils/formatting.dart';
import '../../widgets/app_widgets.dart';
import '../profile/complaint_screen.dart';

class OrderDetailScreen extends StatefulWidget {
  final String orderId;
  const OrderDetailScreen({super.key, required this.orderId});

  @override
  State<OrderDetailScreen> createState() => _OrderDetailScreenState();
}

class _OrderDetailScreenState extends State<OrderDetailScreen> {
  OrderDetail? _order;
  String? _error;
  int _selectedRating = 0;
  final _ratingCommentController = TextEditingController();
  bool _submittingRating = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  @override
  void dispose() {
    _ratingCommentController.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    if (_error != null) setState(() => _error = null);
    try {
      final order = await OrderService.instance.getOrderDetail(widget.orderId);
      if (mounted) setState(() => _order = order);
    } catch (e) {
      if (mounted) setState(() => _error = errorText(e, 'تعذّر تحميل الطلب.'));
    }
  }

  Future<void> _submitRating() async {
    setState(() => _submittingRating = true);
    try {
      final comment = _ratingCommentController.text.trim();
      await OrderService.instance.rateOrder(orderId: widget.orderId, rating: _selectedRating, comment: comment.isEmpty ? null : comment);
      await _load();
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(const SnackBar(content: Text('شكرًا على تقييمك.')));
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(errorText(e, 'تعذّر إرسال التقييم.'))));
    }
    if (mounted) setState(() => _submittingRating = false);
  }

  @override
  Widget build(BuildContext context) {
    final order = _order;
    return Scaffold(
      appBar: AppBar(title: const Text('تفاصيل الطلب')),
      body: order == null
          ? (_error != null ? StateMessage.error(message: _error!, onRetry: _load) : const Center(child: CircularProgressIndicator()))
          : RefreshIndicator(
              onRefresh: _load,
              child: ContentWidth(
                child: ListView(
                  physics: const AlwaysScrollableScrollPhysics(),
                  padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
                  children: [
                    if (_error != null) ...[ErrorBanner(_error!), const SizedBox(height: 12)],
                    _statusPanel(order),
                    const SizedBox(height: 12),
                    _itemsPanel(order),
                    if (order.status == OrderStatus.completed) ...[const SizedBox(height: 12), _ratingPanel(order)],
                    const SizedBox(height: 12),
                    TextButton.icon(
                      icon: const Icon(Icons.support_agent),
                      label: const Text('عندك مشكلة بهالطلب؟'),
                      onPressed: () => Navigator.of(context).push(MaterialPageRoute(builder: (_) => ComplaintScreen(orderId: order.id))),
                    ),
                  ],
                ),
              ),
            ),
    );
  }

  Widget _statusPanel(OrderDetail order) {
    final step = switch (order.status) { OrderStatus.pending => 0, OrderStatus.accepted => 1, OrderStatus.completed => 2, OrderStatus.rejected => -1 };
    return Panel(
      child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Wrap(alignment: WrapAlignment.spaceBetween, crossAxisAlignment: WrapCrossAlignment.center, runSpacing: 6, children: [
          StatusChip(order.status),
          Text(DateFormat('yyyy/MM/dd  HH:mm').format(order.createdAtUtc.toLocal()),
              textDirection: TextDirection.ltr, style: const TextStyle(color: AppColors.ink2, fontSize: 12.5)),
        ]),
        if (step >= 0) ...[
          const SizedBox(height: 20),
          Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            for (final (i, label, icon) in [(0, 'وصلنا', Icons.receipt_long), (1, 'عم يتجهّز', Icons.inventory_2_outlined), (2, 'تسلّم', Icons.home_outlined)])
              Expanded(
                child: Column(children: [
                  Row(children: [
                    Expanded(child: Container(height: 3, color: i == 0 ? Colors.transparent : (i <= step ? AppColors.accent : AppColors.line))),
                    CircleAvatar(
                      radius: 18,
                      backgroundColor: i <= step ? AppColors.accent : AppColors.surface2,
                      child: Icon(icon, size: 18, color: i <= step ? Colors.white : AppColors.ink2),
                    ),
                    Expanded(child: Container(height: 3, color: i == 2 ? Colors.transparent : (i < step ? AppColors.accent : AppColors.line))),
                  ]),
                  const SizedBox(height: 6),
                  Text(label, style: TextStyle(fontSize: 12.5, fontWeight: i == step ? FontWeight.w700 : FontWeight.w400)),
                ]),
              ),
          ]),
        ],
        if (order.status == OrderStatus.rejected && order.rejectionReason != null) ...[
          const SizedBox(height: 14),
          ErrorBanner('السبب: ${order.rejectionReason}'),
        ],
        if (order.deliveryNote != null) ...[
          const SizedBox(height: 14),
          Text('ملاحظتك: ${order.deliveryNote}', style: const TextStyle(color: AppColors.ink2, height: 1.5)),
        ],
      ]),
    );
  }

  Widget _itemsPanel(OrderDetail order) => Panel(
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          const Text('الأصناف', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
          const SizedBox(height: 8),
          for (final item in order.items)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 8),
              child: Row(children: [
                Expanded(
                  child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                    Text(item.productName, style: const TextStyle(fontWeight: FontWeight.w700)),
                    Text('${formatQuantity(item.quantity)} ${item.unitName} × ${item.estimatedUnitPrice.toStringAsFixed(3)}',
                        style: const TextStyle(color: AppColors.ink2, fontSize: 12.5)),
                  ]),
                ),
                const SizedBox(width: 12),
                Text(formatMoney(item.lineTotal)),
              ]),
            ),
          const Divider(height: 20),
          if (order.couponCode != null || order.offersSaving > 0)
            AmountRow('المجموع', formatMoney(order.offersSaving > 0 ? order.linesTotal : order.subtotal)),
          if (order.offersSaving > 0)
            AmountRow('توفير العروض', '\u2066-${order.offersSaving.toStringAsFixed(3)}\u2069 د.أ', color: AppColors.green),
          if (order.couponCode != null) ...[
            AmountRow('خصم الكود ${order.couponCode}', '\u2066-${order.couponDiscount.toStringAsFixed(3)}\u2069 د.أ', color: AppColors.green),
          ],
          AmountRow('الإجمالي التقديري', formatMoney(order.total), strong: true),
        ]),
      );

  Widget _ratingPanel(OrderDetail order) {
    final rated = order.rating != null;
    final value = order.rating ?? _selectedRating;
    return Panel(
      child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Text(rated ? 'تقييمك' : 'كيف كان طلبك؟', style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
        const SizedBox(height: 8),
        Row(
          mainAxisAlignment: MainAxisAlignment.center,
          children: List.generate(
            5,
            (i) => IconButton(
              tooltip: '${i + 1} من 5',
              iconSize: 32,
              padding: const EdgeInsets.all(6),
              icon: Icon(i < value ? Icons.star_rounded : Icons.star_outline_rounded, color: const Color(0xFFE0A100)),
              onPressed: rated ? null : () => setState(() => _selectedRating = i + 1),
            ),
          ),
        ),
        if (rated && order.ratingComment != null) Text(order.ratingComment!, textAlign: TextAlign.center, style: const TextStyle(color: AppColors.ink2)),
        if (!rated) ...[
          const SizedBox(height: 8),
          TextField(controller: _ratingCommentController, maxLines: 2, decoration: const InputDecoration(hintText: 'تعليق (اختياري)')),
          const SizedBox(height: 12),
          LoadingButton(label: 'أرسل التقييم', loading: _submittingRating, onPressed: _selectedRating == 0 ? null : _submitRating),
        ],
      ]),
    );
  }
}
