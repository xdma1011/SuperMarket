import 'dart:typed_data';

/// المتصفح ما بيقدر يوصل لطابعة خام.
const canPrint = false, hasUsbPrinters = false;
Future<void> sendToNetwork(String host, int port, Uint8List bytes) => throw UnsupportedError('');
Future<void> sendToUsb(String name, Uint8List bytes) => throw UnsupportedError('');
Future<List<String>> usbPrinters() async => const [];
