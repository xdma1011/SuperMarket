/// توحيد النص للبحث، من الجهتين: بلا تشكيل ولا همزات، أرقام عربية = إنجليزية، وحرف مكرّر = مرة ("حلييب" بتلاقي "حليب").
String foldForSearch(String s) => s
    .toLowerCase()
    .replaceAllMapped(RegExp('[٠-٩]'), (m) => '${m[0]!.codeUnitAt(0) - 0x660}')
    .replaceAll(RegExp('[\u064B-\u0652\u0640ء]'), '')
    .replaceAll(RegExp('[أإآٱ]'), 'ا')
    .replaceAll('ؤ', 'و')
    .replaceAll('ئ', 'ي')
    .replaceAll('ة', 'ه')
    .replaceAll('ى', 'ي')
    .replaceAll(RegExp(r'[\-_/(),،]'), ' ')
    .replaceAllMapped(RegExp(r'([^\d\s.])\1+'), (m) => m[1]!);
