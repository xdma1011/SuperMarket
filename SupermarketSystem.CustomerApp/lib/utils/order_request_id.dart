import 'dart:math';

/// رقم الطلب عند السيرفر (clientRequestId): النت بينقطع بعد ما الطلب يوصل، والزبون بيكبس "أرسل" مرة تانية - نفس الرقم = نفس
/// الطلب، فما بينعمل طلبين. أي تغيير بالطلب نفسه (صنف، كمية، فرع، عنوان، كوبون) أو نجاح الإرسال = رقم جديد.
class OrderRequestId {
  String? _signature;
  String? _id;

  String forOrder(String signature) {
    if (_id == null || _signature != signature) {
      _signature = signature;
      _id = newGuid();
    }
    return _id!;
  }

  void done() {
    _signature = null;
    _id = null;
  }
}

/// GUID عشوائي (نسخة 4).
String newGuid() {
  final random = Random.secure();
  final bytes = List<int>.generate(16, (_) => random.nextInt(256));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  final hex = bytes.map((b) => b.toRadixString(16).padLeft(2, '0')).join();
  return '${hex.substring(0, 8)}-${hex.substring(8, 12)}-${hex.substring(12, 16)}-${hex.substring(16, 20)}-${hex.substring(20)}';
}
