import 'package:flutter/material.dart';
import '../../services/customer_service.dart';
import '../../theme/app_theme.dart';
import '../../widgets/app_widgets.dart';

class ComplaintScreen extends StatefulWidget {
  /// شكوى على طلب معيّن (من تفاصيل الطلب)، أو عامة.
  final String? orderId;
  const ComplaintScreen({super.key, this.orderId});

  @override
  State<ComplaintScreen> createState() => _ComplaintScreenState();
}

class _ComplaintScreenState extends State<ComplaintScreen> {
  final _textController = TextEditingController();
  bool _sending = false;
  String? _error;

  @override
  void dispose() {
    _textController.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    final text = _textController.text.trim();
    if (text.isEmpty) {
      setState(() => _error = 'اكتبلنا شو صار معك.');
      return;
    }

    setState(() {
      _sending = true;
      _error = null;
    });

    try {
      await CustomerService.instance.fileComplaint(orderId: widget.orderId, text: text);
      if (!mounted) return;
      final messenger = ScaffoldMessenger.of(context);
      Navigator.of(context).pop();
      messenger.showSnackBar(const SnackBar(content: Text('وصلتنا شكواك، ورح نتواصل معك.')));
    } catch (e) {
      if (!mounted) return;
      setState(() {
        _error = errorText(e, 'تعذّر إرسال الشكوى.');
        _sending = false;
      });
    }
  }

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: Text(widget.orderId == null ? 'تقديم شكوى' : 'مشكلة بالطلب')),
        body: ContentWidth(
          child: ListView(
            padding: const EdgeInsets.all(16),
            children: [
              const Text('احكيلنا شو صار معك، والإدارة بتقرأ كل شكوى.', style: TextStyle(color: AppColors.ink2, height: 1.6)),
              const SizedBox(height: 16),
              TextField(controller: _textController, maxLines: 6, maxLength: 1000, decoration: const InputDecoration(hintText: 'اكتب هون…')),
              if (_error != null) ...[const SizedBox(height: 12), ErrorBanner(_error!)],
              const SizedBox(height: 16),
              LoadingButton(label: 'أرسل', loading: _sending, onPressed: _submit),
            ],
          ),
        ),
      );
}
