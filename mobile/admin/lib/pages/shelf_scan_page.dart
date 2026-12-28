import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:mobile_scanner/mobile_scanner.dart';
import 'package:spkt_core/spkt_core.dart';

/// كاميرا بتقرا باركود الصنف وهو ماشي جنب الرف: مسح ← عدّ ← وبترجع جاهزة للي بعده.
class ShelfScanPage extends StatefulWidget {
  /// بيفتح عدّ الصنف وبيستنى لحد ما يتسكّر. بيرجّع رسالة لو الباركود مش معروف.
  final Future<String?> Function(BuildContext context, String code) onCode;

  /// للاختبار: كاميرا وهمية.
  final Widget Function(ValueChanged<String> onCode)? camera;
  const ShelfScanPage({super.key, required this.onCode, this.camera});
  @override
  State<ShelfScanPage> createState() => _ShelfScanPageState();
}

class _ShelfScanPageState extends State<ShelfScanPage> {
  /// العلبة بتضل قدام الكاميرا بعد ما يتسكّر العدّ: ما بينفتح من جديد إلا لو بعّدها هالمدة.
  static const _sameItemPause = Duration(milliseconds: 1500);
  late final _camera = widget.camera != null
      ? null
      : MobileScannerController(formats: const [BarcodeFormat.ean13, BarcodeFormat.ean8, BarcodeFormat.upcA, BarcodeFormat.upcE, BarcodeFormat.code128, BarcodeFormat.code39, BarcodeFormat.itf14]);
  String? _last, _message;
  DateTime _lastSeen = DateTime(2000);
  bool _busy = false;

  @override
  void dispose() {
    _camera?.dispose();
    super.dispose();
  }

  Future<void> _seen(String raw) async {
    final code = raw.trim(), now = DateTime.now();
    if (code.isEmpty || _busy || !mounted || ModalRoute.of(context)?.isCurrent == false) return;
    final same = code == _last && now.difference(_lastSeen) < _sameItemPause;
    _last = code;
    _lastSeen = now;
    if (same) return;
    HapticFeedback.mediumImpact();
    setState(() {
      _busy = true;
      _message = null;
    });
    String? message;
    try {
      message = await widget.onCode(context, code);
    } catch (e) {
      message = errorText(e);
    }
    _lastSeen = DateTime.now();
    if (mounted) {
      setState(() {
        _busy = false;
        _message = message;
      });
    }
  }

  static String _problem(MobileScannerException e) => switch (e.errorCode) {
        MobileScannerErrorCode.permissionDenied => 'التطبيق ما معه إذن الكاميرا. افتح إعدادات التلفون ← التطبيقات ← إدارة المحل ← الأذونات، واسمح للكاميرا.',
        MobileScannerErrorCode.unsupported => 'هالجهاز ما بيقدر يمسح بالكاميرا. ابحث عن الصنف بالاسم.',
        _ => 'الكاميرا ما اشتغلت. ارجع وجرّب مرة تانية.',
      };

  @override
  Widget build(BuildContext context) {
    final camera = _camera;
    return Scaffold(
      backgroundColor: Colors.black,
      appBar: AppBar(
        title: const Text('امسح باركود الصنف'),
        actions: [
          if (camera != null)
            ValueListenableBuilder(
              valueListenable: camera,
              builder: (context, state, _) => state.torchState == TorchState.unavailable
                  ? const SizedBox.shrink()
                  : IconButton(tooltip: 'الكشّاف', onPressed: camera.toggleTorch, icon: Icon(state.torchState == TorchState.on ? Icons.flash_on : Icons.flash_off)),
            ),
        ],
      ),
      body: Stack(fit: StackFit.expand, children: [
        widget.camera?.call(_seen) ??
            MobileScanner(
              controller: camera,
              onDetect: (capture) {
                final code = capture.barcodes.map((b) => b.rawValue).whereType<String>().firstOrNull;
                if (code != null) _seen(code);
              },
              errorBuilder: (context, e) => Center(child: Padding(padding: const EdgeInsets.all(24), child: MessageBanner(_problem(e)))),
            ),
        IgnorePointer(
          child: Center(
            child: FractionallySizedBox(
              widthFactor: .8,
              child: AspectRatio(aspectRatio: 1.9, child: DecoratedBox(decoration: BoxDecoration(border: Border.all(color: Colors.white, width: 3), borderRadius: BorderRadius.circular(20)))),
            ),
          ),
        ),
        SafeArea(
          child: Align(
            alignment: Alignment.bottomCenter,
            child: Padding(
              padding: const EdgeInsets.all(20),
              child: Column(mainAxisSize: MainAxisSize.min, children: [
                if (_message != null) MessageBanner(_message!, kind: BannerKind.warning),
                const SizedBox(height: 12),
                Text(_busy ? 'جارٍ فتح الصنف…' : 'حط الباركود جوّا الإطار. بعد كل صنف امسح اللي بعده.', textAlign: TextAlign.center, style: const TextStyle(color: Colors.white, shadows: [Shadow(blurRadius: 6)])),
              ]),
            ),
          ),
        ),
      ]),
    );
  }
}
