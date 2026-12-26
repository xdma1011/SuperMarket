/// الدينار ألف فلس: ثلاث خانات دايمًا.
String formatMoney(double value) => '${value.toStringAsFixed(3)} د.أ';

/// تقريب لأقرب فلس (النص لفوق) - نفس تقريب السطر بالسيرفر، فمجموع السلة بيطلع زي الفاتورة. الإضافة الصغيرة لأن double
/// بيخزّن 1.0005 كأنها 1.000499999.
double roundMoney(double value) => value < 0 ? -roundMoney(-value) : (value * 1000 + 1e-6).round() / 1000;

/// 2 بدل 2.000، و1.25 بتضل 1.25 (الوزن) - قبل كانت بتتقرّب لرقم صحيح والزبون بيشوف كمية غلط.
String formatQuantity(double value) {
  final text = value.toStringAsFixed(3);
  return text.replaceFirst(RegExp(r'\.?0+$'), '');
}

/// "٠٧٩..." من كيبورد عربي بتصير "079...".
String latinDigits(String value) => value.replaceAllMapped(
      RegExp('[٠-٩۰-۹]'),
      (m) {
        final c = m[0]!.codeUnitAt(0);
        return String.fromCharCode(0x30 + (c >= 0x06F0 ? c - 0x06F0 : c - 0x0660));
      },
    );

/// موبايل أردني بأي صيغة (079، 79، 96279، +96279، 0096279) بيصير 07XXXXXXXX؛ null = رقم مش صحيح.
/// نفس قاعدة CustomerAppPhone.Canonical بالسيرفر.
String? jordanMobile(String value) {
  final digits = latinDigits(value).replaceAll(RegExp(r'\D'), '');
  final match = RegExp(r'^(?:00962|962)?0?(7[789]\d{7})$').firstMatch(digits);
  return match == null ? null : '0${match[1]}';
}
