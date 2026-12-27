/// عنوان السيرفر من كتابة المستخدم: "192.168.1.20" أو "https://shop.example.com" أو رابط منسوخ كامل.
/// بيرجّع العنوان الكامل لحد /api/v1، أو بيرمي [FormatException] برسالة عربية جاهزة.
///
/// http مسموح بس على شبكة المحل: على الإنترنت كلمة السر والمبيعات بتمشي مكشوفة لأي حدا بالطريق.
String parseServerAddress(String input) {
  const digits = '٠١٢٣٤٥٦٧٨٩';
  var text = input.replaceAll(RegExp(r'[\s\u200e\u200f\u2066-\u2069]'), '').replaceAllMapped(RegExp('[٠-٩]'), (m) => '${digits.indexOf(m[0]!)}');
  if (text.isEmpty) throw const FormatException('اكتب عنوان السيرفر.');
  const wrong = FormatException('العنوان مش مزبوط. مثال: 192.168.1.20 أو https://shop.example.com');

  final typedScheme = text.contains('://');
  final Uri uri;
  try {
    uri = Uri.parse(typedScheme ? text : 'http://$text');
  } on FormatException {
    throw wrong;
  }
  final host = uri.host;
  if (!const ['http', 'https'].contains(uri.scheme) || uri.userInfo.isNotEmpty || uri.port < 1 || uri.port > 65535) throw wrong;
  if (!RegExp(r'^[a-zA-Z0-9]([a-zA-Z0-9.-]*[a-zA-Z0-9])?$').hasMatch(host) || host.contains('..')) throw wrong;
  if (RegExp(r'^[\d.]+$').hasMatch(host) && _ipv4(host) == null) throw wrong;

  final local = isLocalHost(host);
  if (typedScheme && uri.scheme == 'http' && !local) {
    throw const FormatException('سيرفر على الإنترنت لازم https، عشان كلمة السر ما تنكشف.');
  }
  final scheme = typedScheme ? uri.scheme : (local ? 'http' : 'https');
  // بلا http:// وبلا منفذ على شبكة المحل = المنفذ الافتراضي للسيرفر.
  // (‎:80 المكتوبة بـUri بتختفي لأنها منفذ http العادي، فبنفحص النص نفسه.)
  final typedPort = RegExp(r'^[^/]*:\d+(/|$)').hasMatch(text);
  final port = uri.hasPort ? ':${uri.port}' : (local && !typedScheme && !typedPort ? ':5000' : '');
  final path = uri.path.replaceFirst(RegExp(r'/(api/v1|swagger)(/.*)?$'), '').replaceFirst(RegExp(r'/+$'), '');
  return '$scheme://$host$port$path/api/v1';
}

List<int>? _ipv4(String host) {
  final parts = host.split('.').map(int.tryParse).toList();
  return parts.length == 4 && parts.every((p) => p != null && p <= 255) ? parts.cast<int>() : null;
}

/// نفس الجهاز، شبكة داخلية، VPN (‎100.64/10)، أو اسم كمبيوتر على الشبكة.
bool isLocalHost(String host) {
  final ip = _ipv4(host);
  if (ip == null) return !host.contains('.') || host.toLowerCase().endsWith('.local');
  return switch (ip[0]) {
    10 || 127 => true,
    172 => ip[1] >= 16 && ip[1] <= 31,
    192 => ip[1] == 168,
    100 => ip[1] >= 64 && ip[1] <= 127,
    _ => false,
  };
}

/// العنوان زي ما بينعرض للمستخدم، بلا /api/v1.
String displayServer(String baseUrl) => baseUrl.replaceFirst(RegExp(r'/api/v1$'), '');
