import 'dart:typed_data';

import 'package:spkt_core/spkt_core.dart';

import 'printer_link.dart' if (dart.library.io) 'printer_link_io.dart' as link;
import 'receipt.dart';

enum PrinterKind { none, network, usb }

class PrinterSettings {
  final PrinterKind kind;
  final String host, usbName;
  final int port, width;

  /// الدرج موصول بالطابعة: بينفتح لحاله مع بيعة الكاش ومع "فتح الصندوق".
  final bool drawer;
  const PrinterSettings({this.kind = PrinterKind.none, this.host = '', this.port = 9100, this.usbName = '', this.width = 576, this.drawer = false});
  PrinterSettings.fromJson(Map<String, dynamic> j)
      : kind = PrinterKind.values.asNameMap()[j['kind']] ?? PrinterKind.none,
        host = j['host'] ?? '',
        usbName = j['usbName'] ?? '',
        port = j['port'] ?? 9100,
        width = j['width'] ?? 576,
        drawer = j['drawer'] == true;
  Map<String, dynamic> toJson() => {'kind': kind.name, 'host': host, 'usbName': usbName, 'port': port, 'width': width, 'drawer': drawer};

  bool get ready => switch (kind) { PrinterKind.none => false, PrinterKind.network => host.isNotEmpty, PrinterKind.usb => usbName.isNotEmpty };
}

/// فشل الطباعة ما بيلمس البيعة: البيعة محفوظة قبل ما نوصل لهون.
class ReceiptPrinter {
  static const _key = 'printer';
  final DeviceStore disk;
  PrinterSettings settings = const PrinterSettings();
  Receipt? last;
  ReceiptPrinter(this.disk);

  static bool get supported => link.canPrint;
  static bool get usb => link.hasUsbPrinters;
  static Future<List<String>> names() => link.usbPrinters();

  Future<void> load() async {
    final j = await disk.readJson(_key);
    if (j != null) settings = PrinterSettings.fromJson(j);
  }

  Future<void> save(PrinterSettings value) async {
    await disk.writeJson(_key, value.toJson());
    settings = value;
  }

  Future<void> _send(Uint8List bytes, PrinterSettings to) =>
      to.kind == PrinterKind.usb ? link.sendToUsb(to.usbName, bytes) : link.sendToNetwork(to.host, to.port, bytes);

  /// null = انطبعت (أو ما في طابعة أصلًا)، وإلا سبب الفشل بالعربي.
  Future<String?> print(Receipt receipt, {bool openDrawer = false, PrinterSettings? using}) async {
    last = receipt;
    final to = using ?? settings;
    if (!to.ready || !supported) return null;
    try {
      await _send(await receiptBytes(receipt, to.width, openDrawer: openDrawer && to.drawer), to);
      return null;
    } catch (e) {
      return e is String ? e : 'صار خطأ بالطباعة.';
    }
  }

  Future<String?> openDrawer() async {
    if (!settings.ready || !settings.drawer || !supported) return null;
    try {
      await _send(Uint8List.fromList(drawerPulse), settings);
      return null;
    } catch (e) {
      return e is String ? e : 'الدرج ما انفتح.';
    }
  }
}
