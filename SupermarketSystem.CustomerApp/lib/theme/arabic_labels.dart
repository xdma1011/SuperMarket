import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';

/// نصوص Flutter الجاهزة (قائمة النسخ واللصق، زر الرجوع) بالعربي. بلا flutter_localizations لأنها بتجبر ترقية حزمة intl.
class ArabicLabels extends DefaultMaterialLocalizations {
  const ArabicLabels();

  static const delegate = _ArabicLabelsDelegate();

  @override
  String get backButtonTooltip => 'رجوع';
  @override
  String get closeButtonTooltip => 'إغلاق';
  @override
  String get copyButtonLabel => 'نسخ';
  @override
  String get cutButtonLabel => 'قص';
  @override
  String get pasteButtonLabel => 'لصق';
  @override
  String get selectAllButtonLabel => 'تحديد الكل';
  @override
  String get lookUpButtonLabel => 'بحث عن المعنى';
  @override
  String get searchWebButtonLabel => 'بحث بالإنترنت';
  @override
  String get shareButtonLabel => 'مشاركة';
  @override
  String get alertDialogLabel => 'تنبيه';
  @override
  String get dialogLabel => 'نافذة';
  @override
  String get modalBarrierDismissLabel => 'إغلاق';
}

class _ArabicLabelsDelegate extends LocalizationsDelegate<MaterialLocalizations> {
  const _ArabicLabelsDelegate();

  @override
  bool isSupported(Locale locale) => true;

  @override
  Future<MaterialLocalizations> load(Locale locale) => SynchronousFuture(const ArabicLabels());

  @override
  bool shouldReload(_ArabicLabelsDelegate old) => false;
}
