import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:image_picker/image_picker.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import '../src/models.dart';
import 'void_screen.dart' show ChoicePill;

/// صورة فاتورة المورد: السيرفر بيقراها وبيحفظها مسودة، والإدارة بتراجعها. الكاشير ما بيعتمد إشي.
class UploadScreen extends StatefulWidget {
  final CashierStore store;

  /// للاختبار بس: بدل الكاميرا والملفات الحقيقية.
  final Future<XFile?> Function(ImageSource source)? pick;
  const UploadScreen({super.key, required this.store, this.pick});
  @override
  State<UploadScreen> createState() => _UploadScreenState();
}

class _UploadScreenState extends State<UploadScreen> {
  final _amount = TextEditingController();
  Uint8List? _image;
  String _name = '', _type = '';

  /// مفتاح لكل صورة، وبيضل نفسه لحد ما ينجح الرفع: القراءة بطيئة، ومحاولة بعد انقطاع كانت بتسحب المبلغ من الصندوق مرتين.
  String _requestId = newRequestId();
  bool _paidNow = false, _busy = false;
  String? _methodId;
  (String, BannerKind)? _message;

  bool get _hasCamera => !kIsWeb && defaultTargetPlatform == TargetPlatform.android;
  List<PaymentMethod> get _methods => widget.store.paymentMethods;
  PaymentMethod? get _method =>
      _methods.where((m) => m.id == _methodId).firstOrNull ?? _methods.where((m) => m.isCash).firstOrNull ?? _methods.firstOrNull;

  @override
  void dispose() {
    _amount.dispose();
    super.dispose();
  }

  void _say(String text, [BannerKind kind = BannerKind.error]) => setState(() => _message = (text, kind));

  Future<void> _choose(ImageSource source) async {
    try {
      final file = await (widget.pick?.call(source) ?? ImagePicker().pickImage(source: source, maxWidth: 2400, imageQuality: 88));
      if (file == null) return;
      final bytes = await file.readAsBytes();
      final type = switch (file.name.toLowerCase().split('.').last) { 'png' => 'image/png', 'webp' => 'image/webp', 'jpg' || 'jpeg' => 'image/jpeg', _ => file.mimeType ?? 'image/jpeg' };
      if (!mounted) return;
      if (bytes.isEmpty || !type.startsWith('image/')) return _say('هالملف مش صورة. اختار JPG أو PNG.');
      setState(() {
        _image = bytes;
        _name = file.name.isEmpty ? 'invoice.jpg' : file.name;
        _type = type;
        _requestId = newRequestId();
        _message = null;
      });
    } catch (e) {
      debugPrint('pick: $e');
      if (mounted) _say('ما قدرنا نفتح الصورة. تأكد من إذن الكاميرا أو جرّب صورة تانية.');
    }
  }

  Future<void> _upload() async {
    final image = _image;
    if (_busy || image == null) return;
    Dec? amount;
    if (_paidNow) {
      amount = Dec.tryParseInput(_amount.text);
      if (amount == null || !amount.isPositive || amount != amount.round(3)) return _say('اكتب المبلغ اللي دفعته للمورد، رقم أكبر من صفر.');
      if (_method == null) return _say('طرق الدفع لسا ما وصلت من السيرفر. اعمل مزامنة مرة وحدة.');
    }
    setState(() {
      _busy = true;
      _message = null;
    });
    try {
      await widget.store.api.upload(
          '/purchase-invoices/drafts/from-image',
          {
            'branchId': widget.store.branchId, 'clientRequestId': _requestId, //
            if (amount != null) 'paidNowAmount': '$amount', if (amount != null) 'paidNowPaymentMethodId': _method!.id,
          },
          image,
          fileName: _name,
          contentType: _type);
      _image = null;
      _requestId = newRequestId();
      _paidNow = false;
      _amount.clear();
      _message = (
        amount == null ? 'وصلت الفاتورة وانقرأت. بانتظار مراجعة الإدارة.' : 'وصلت الفاتورة، وانسجّل ${amount.money} د.أ طالع من الصندوق. بانتظار مراجعة الإدارة.',
        BannerKind.success
      );
    } catch (e) {
      _message = ('${errorText(e)}\nالصورة لسا موجودة، جرّب مرة تانية.', BannerKind.error);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) => LayoutBuilder(builder: (context, box) {
        final image = _imagePanel(box.maxWidth >= 820 ? 420 : 240), form = _form();
        if (box.maxWidth >= 820) {
          return Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 1080),
              child: SingleChildScrollView(
                  padding: const EdgeInsets.all(16),
                  child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [Expanded(flex: 6, child: image), const SizedBox(width: 16), Expanded(flex: 5, child: form)])),
            ),
          );
        }
        return ListView(padding: const EdgeInsets.all(16), children: [image, const SizedBox(height: 12), form]);
      });

  Widget _imagePanel(double height) => Panel(
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Container(
            height: height,
            clipBehavior: Clip.antiAlias,
            decoration: BoxDecoration(color: AppColors.surface2, borderRadius: BorderRadius.circular(14)),
            child: _image == null
                ? const EmptyState(icon: Icons.document_scanner_outlined, title: 'صورة فاتورة المورد', message: 'واضحة وكاملة، والأرقام مقروءة.')
                : Image.memory(_image!, fit: BoxFit.contain, errorBuilder: (_, __, ___) => const EmptyState(icon: Icons.image_outlined, title: 'الصورة جاهزة للرفع')),
          ),
          const SizedBox(height: 12),
          Row(children: [
            if (_hasCamera) ...[
              Expanded(child: FilledButton.icon(key: const Key('camera'), onPressed: _busy ? null : () => _choose(ImageSource.camera), icon: const Icon(Icons.photo_camera_outlined, size: 20), label: const Text('صوّر'))),
              const SizedBox(width: 8),
            ],
            Expanded(child: OutlinedButton.icon(key: const Key('gallery'), onPressed: _busy ? null : () => _choose(ImageSource.gallery), icon: const Icon(Icons.image_outlined, size: 20), label: const Text('اختار صورة'))),
          ]),
        ]),
      );

  Widget _form() => Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        if (_message != null) ...[MessageBanner(_message!.$1, kind: _message!.$2), const SizedBox(height: 12)],
        Panel(
          child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            SwitchListTile(
              key: const Key('paidNow'),
              contentPadding: EdgeInsets.zero,
              value: _paidNow,
              onChanged: _busy ? null : (v) => setState(() => _paidNow = v),
              title: const Text('دفعت للمورد هلق', style: TextStyle(fontWeight: FontWeight.w700)),
              subtitle: const Text('المبلغ بينكتب بالصندوق فورًا، فالتقفيل بيطلع صح.', style: TextStyle(fontSize: 13, color: AppColors.ink2)),
            ),
            if (_paidNow) ...[
              const SizedBox(height: 8),
              TextField(
                  key: const Key('paidAmount'),
                  controller: _amount,
                  keyboardType: const TextInputType.numberWithOptions(decimal: true),
                  style: const TextStyle(fontSize: 20, fontWeight: FontWeight.w700),
                  decoration: const InputDecoration(labelText: 'المبلغ المدفوع', suffixText: 'د.أ', prefixIcon: Icon(Icons.payments_outlined))),
              const SizedBox(height: 10),
              Wrap(spacing: 8, runSpacing: 8, children: [for (final m in _methods) ChoicePill(m.title, selected: _method?.id == m.id, onTap: () => setState(() => _methodId = m.id))]),
            ],
          ]),
        ),
        const SizedBox(height: 12),
        if (_busy) const Padding(padding: EdgeInsets.only(bottom: 12), child: LinearProgressIndicator()),
        FilledButton.icon(
            key: const Key('upload'),
            onPressed: _busy || _image == null ? null : _upload,
            icon: const Icon(Icons.cloud_upload_outlined),
            label: Text(_busy ? 'جارٍ الرفع والقراءة…' : 'ارفع الفاتورة', overflow: TextOverflow.ellipsis)),
      ]);
}
