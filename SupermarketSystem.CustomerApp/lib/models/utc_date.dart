/// السيرفر بيبعت أوقات UTC أحيانًا بلا "Z" (SQL Server) - DateTime.parse بيعتبرها وقت محلي، فـtoLocal ما بتحوّل شي.
DateTime parseUtc(String value) {
  final hasZone = RegExp(r'(Z|[+-]\d{2}:?\d{2})$', caseSensitive: false).hasMatch(value);
  return DateTime.parse(hasZone ? value : '${value}Z');
}
