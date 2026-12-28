import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:spkt_core/spkt_core.dart';

import 'models.dart';

/// فاتورة جاهزة للطباعة: نسخة من السلة لحظة البيع.
class Receipt {
  final String number, cashier, payment;
  final String? shop, customer;
  final DateTime at;
  final List<(String name, String quantity, String total)> lines;
  final Dec total;
  final Dec? received, saved, debt;
  Receipt({required this.number, required this.cashier, required this.payment, required this.at, required List<CartLine> cart, this.shop, this.customer, this.received, this.debt})
      : lines = [for (final l in cart) (l.product.name, '${l.quantity} ${l.unit.name} × ${l.unitPrice.money}', l.total.money)],
        total = sumDec(cart.map((l) => l.total)),
        saved = sumDec(cart.map((l) => l.promotionAmount)).round(3);

  /// فاتورة طلب من تطبيق الزبائن: الإجمالي من السيرفر، والفرق عن أسعار الأصناف (كوبون أو عرض) بيبين كتوفير.
  Receipt.order({required this.number, required this.cashier, required this.payment, required this.at, required this.total, required List<(String, Dec, String, Dec)> items, this.shop, this.customer})
      : lines = [for (final (name, quantity, unit, price) in items) (name, '$quantity $unit × ${price.money}', (quantity * price).round(3).money)],
        saved = _positive(sumDec(items.map((i) => (i.$2 * i.$4).round(3))) - total),
        received = null,
        debt = null;
  static Dec _positive(Dec v) => v.isPositive ? v : Dec.zero;
}

/// الفاتورة بتنرسم **صورة** وبتنبعت للطابعة نقط، مش نص: العربي بيطلع صح ومشبوك على أي طابعة، بلا صفحات ترميز
/// (كاشير ويندوز القديم كان يبعت Windows-1256، والحروف كانت بتعتمد على موديل الطابعة).
Future<ui.Image> drawReceipt(Receipt r, int width) async {
  final recorder = ui.PictureRecorder();
  final canvas = Canvas(recorder);
  final scale = width / 576;
  const pad = 8.0;
  final inner = width - pad * 2;
  var y = 12.0;

  TextStyle style(double size, bool bold, Color color) => TextStyle(
      fontFamily: 'packages/spkt_core/NotoSansArabic',
      // الخط العربي ما فيه حروف لاتينية (SI-1842) ولا ×.
      fontFamilyFallback: const ['Segoe UI', 'Arial', 'Roboto', 'DejaVu Sans'],
      fontSize: size * scale,
      height: 1.45,
      fontWeight: bold ? FontWeight.w700 : FontWeight.w400,
      color: color);

  void line(String value, double size, {bool bold = false, TextAlign align = TextAlign.center}) {
    final p = TextPainter(text: TextSpan(text: value, style: style(size, bold, Colors.black)), textAlign: align, textDirection: TextDirection.rtl)
      ..layout(minWidth: inner, maxWidth: inner)
      ..paint(canvas, Offset(pad, y));
    y += p.height;
  }

  /// [boxed] = أبيض على شريط أسود (الإجمالي).
  void row(String right, String left, double size, {bool bold = false, bool boxed = false}) {
    final color = boxed ? Colors.white : Colors.black, side = boxed ? 12.0 : 0.0, room = inner - side * 2;
    final amount = TextPainter(
        text: TextSpan(text: left, style: style(size, bold, color)), textDirection: RegExp('[\u0600-\u06FF]').hasMatch(left) ? TextDirection.rtl : TextDirection.ltr)
      ..layout(maxWidth: room * .7);
    final label = TextPainter(text: TextSpan(text: right, style: style(size, bold, color)), textDirection: TextDirection.rtl)..layout(maxWidth: room - amount.width - 12);
    final height = label.height > amount.height ? label.height : amount.height;
    if (boxed) canvas.drawRRect(RRect.fromRectAndRadius(Rect.fromLTWH(pad, y, inner, height), const Radius.circular(8)), Paint()..color = Colors.black);
    label.paint(canvas, Offset(pad + inner - side - label.width, y));
    amount.paint(canvas, Offset(pad + side, y + (height - amount.height) / 2));
    y += height;
  }

  void rule() {
    y += 8;
    for (var x = pad; x < width - pad; x += 12) {
      canvas.drawRect(Rect.fromLTWH(x, y, 7, 2), Paint()..color = Colors.black);
    }
    y += 10;
  }

  // صفحة بيضا أطول من اللازم، وبتنقص على قد المحتوى بالآخر.
  canvas.drawColor(Colors.white, BlendMode.src);
  if (r.shop != null && r.shop!.trim().isNotEmpty) line(r.shop!, 40, bold: true);
  line('فاتورة بيع', 25);
  y += 6;
  row('رقم الفاتورة', r.number, 24, bold: true);
  row('التاريخ', r.at.toLocal().toString().substring(0, 16), 24);
  row('الكاشير', r.cashier, 24);
  if (r.customer != null) row('الزبون', r.customer!, 24);
  rule();
  for (final (name, quantity, total) in r.lines) {
    line(name, 27, bold: true, align: TextAlign.right);
    row(quantity, total, 25);
    y += 5;
  }
  rule();
  if (r.saved != null && r.saved!.isPositive) row('وفّرت بالعروض', r.saved!.money, 25);
  y += 4;
  row('الإجمالي', '${r.total.money} د.أ', 36, bold: true, boxed: true);
  y += 8;
  row('الدفع', r.payment, 25);
  if (r.received != null && r.received! > r.total) {
    row('المستلم', r.received!.money, 25);
    row('الباقي', (r.received! - r.total).money, 28, bold: true);
  }
  if (r.debt != null) row('انضاف عالدين', r.debt!.money, 28, bold: true);
  rule();
  line('شكرًا لزيارتكم', 26, bold: true);
  y += 12;
  final picture = recorder.endRecording();
  return picture.toImage(width, y.ceil());
}

/// أوامر ESC/POS: (نبضة الدرج)، الصورة على دفعات، تغذية ورق، وقص.
Uint8List escPos(Uint8List rgba, int width, int height, {bool openDrawer = false}) {
  final out = BytesBuilder()..add(const [0x1B, 0x40]);
  if (openDrawer) out.add(drawerPulse);
  final rowBytes = (width + 7) ~/ 8;
  // دفعات 128 سطر: ذاكرة أغلب الطابعات الرخيصة ما بتتحمّل صورة طويلة بأمر واحد.
  for (var top = 0; top < height; top += 128) {
    final rows = height - top < 128 ? height - top : 128;
    out.add([0x1D, 0x76, 0x30, 0, rowBytes & 0xFF, rowBytes >> 8, rows & 0xFF, rows >> 8]);
    final band = Uint8List(rowBytes * rows);
    for (var y = 0; y < rows; y++) {
      for (var x = 0; x < width; x++) {
        final i = ((top + y) * width + x) * 4;
        if (rgba[i] + rgba[i + 1] + rgba[i + 2] < 450) band[y * rowBytes + (x >> 3)] |= 0x80 >> (x & 7);
      }
    }
    out.add(band);
  }
  out.add(const [0x1B, 0x64, 4, 0x1D, 0x56, 1]);
  return out.takeBytes();
}

const drawerPulse = [0x1B, 0x70, 0, 25, 250];

Future<Uint8List> receiptBytes(Receipt r, int width, {bool openDrawer = false}) async {
  final image = await drawReceipt(r, width);
  final data = await image.toByteData(format: ui.ImageByteFormat.rawRgba);
  final bytes = escPos(data!.buffer.asUint8List(), image.width, image.height, openDrawer: openDrawer);
  image.dispose();
  return bytes;
}
