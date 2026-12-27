import 'dart:convert';
import 'dart:ffi';
import 'dart:io';
import 'dart:isolate';
import 'dart:typed_data';

import 'package:ffi/ffi.dart';

const canPrint = true;
final hasUsbPrinters = Platform.isWindows;

/// طابعة شبكة: بايتات خام على المنفذ 9100. مهلة قصيرة: طابعة مطفية ما بتوقّف الكاشير.
Future<void> sendToNetwork(String host, int port, Uint8List bytes) async {
  final Socket socket;
  try {
    socket = await Socket.connect(host, port, timeout: const Duration(seconds: 5));
  } on Object {
    throw 'ما في رد من الطابعة $host. تأكد إنها شغّالة وعلى نفس الشبكة.';
  }
  try {
    socket.add(bytes);
    await socket.flush().timeout(const Duration(seconds: 10));
    await socket.close().timeout(const Duration(seconds: 5));
  } on Object {
    throw 'انقطع الاتصال بالطابعة بنص الطباعة.';
  } finally {
    socket.destroy();
  }
}

/// أسماء الطابعات المعرّفة بويندوز.
Future<List<String>> usbPrinters() async {
  if (!Platform.isWindows) return const [];
  final r = await Process.run('powershell', ['-NoProfile', '-Command', r'[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-Printer | ForEach-Object Name'], stdoutEncoding: utf8);
  return const LineSplitter().convert(r.stdout as String).map((l) => l.trim()).where((l) => l.isNotEmpty).toList();
}

/// طابعة USB معرّفة بويندوز: بايتات خام عن طريق Windows Spooler (نفس كاشير ويندوز القديم).
Future<void> sendToUsb(String name, Uint8List bytes) => Isolate.run(() => _spool(name, bytes));

final class _DocInfo extends Struct {
  external Pointer<Utf16> name, output, type;
}

void _spool(String printer, Uint8List bytes) {
  final spooler = DynamicLibrary.open('winspool.drv');
  final open = spooler.lookupFunction<Int32 Function(Pointer<Utf16>, Pointer<IntPtr>, Pointer<Void>), int Function(Pointer<Utf16>, Pointer<IntPtr>, Pointer<Void>)>('OpenPrinterW');
  final startDoc = spooler.lookupFunction<Uint32 Function(IntPtr, Uint32, Pointer<_DocInfo>), int Function(int, int, Pointer<_DocInfo>)>('StartDocPrinterW');
  final write = spooler.lookupFunction<Int32 Function(IntPtr, Pointer<Uint8>, Uint32, Pointer<Uint32>), int Function(int, Pointer<Uint8>, int, Pointer<Uint32>)>('WritePrinter');
  int Function(int) call(String f) => spooler.lookupFunction<Int32 Function(IntPtr), int Function(int)>(f);
  final startPage = call('StartPagePrinter'), endPage = call('EndPagePrinter'), endDoc = call('EndDocPrinter'), close = call('ClosePrinter');

  using((arena) {
    final handle = arena<IntPtr>();
    if (open(printer.toNativeUtf16(allocator: arena), handle, nullptr) == 0) throw 'ما قدرنا نفتح الطابعة "$printer". تأكد إنها معرّفة بويندوز ومشبوكة.';
    try {
      final info = arena<_DocInfo>();
      info.ref
        ..name = 'Receipt'.toNativeUtf16(allocator: arena)
        ..output = nullptr
        ..type = 'RAW'.toNativeUtf16(allocator: arena);
      if (startDoc(handle.value, 1, info) == 0) throw 'ويندوز رفض مهمة الطباعة.';
      try {
        if (startPage(handle.value) == 0) throw 'ويندوز رفض صفحة الطباعة.';
        final data = arena<Uint8>(bytes.length), written = arena<Uint32>();
        data.asTypedList(bytes.length).setAll(0, bytes);
        final ok = write(handle.value, data, bytes.length, written) != 0 && written.value == bytes.length;
        endPage(handle.value);
        if (!ok) throw 'الفاتورة ما وصلت كاملة للطابعة.';
      } finally {
        endDoc(handle.value);
      }
    } finally {
      close(handle.value);
    }
  });
}
