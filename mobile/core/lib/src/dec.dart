/// رقم عشري دقيق (زي decimal بالسيرفر). double ممنوع بأي حساب مصاري: 0.1 + 0.2 مش 0.3، والكاشير لازم يطابق السيرفر بالفلس.
class Dec implements Comparable<Dec> {
  final BigInt _units;
  final int _scale;
  const Dec._(this._units, this._scale);

  static final zero = Dec._(BigInt.zero, 0);
  static final one = Dec._(BigInt.one, 0);
  static final _pattern = RegExp(r'^([+-]?)(\d*)(?:\.(\d*))?(?:[eE]([+-]?\d+))?$');

  static Dec? tryParse(String text) {
    final m = _pattern.firstMatch(text.trim());
    if (m == null) return null;
    final whole = m[2]!, fraction = m[3] ?? '';
    if (whole.isEmpty && fraction.isEmpty) return null;
    var units = BigInt.parse('$whole$fraction');
    var scale = fraction.length - int.parse(m[4] ?? '0');
    if (scale < 0) {
      units *= BigInt.from(10).pow(-scale);
      scale = 0;
    }
    return Dec._(m[1] == '-' ? -units : units, scale);
  }

  /// اللي كتبه الكاشير: الفاصلة عشرية زي النقطة ("150,500" = 150.500)، والأرقام العربية مقبولة. نفس MoneyInput بكاشير ويندوز.
  static Dec? tryParseInput(String text) {
    final western = text.replaceAllMapped(RegExp('[٠-٩]'), (m) => '${m[0]!.codeUnitAt(0) - 0x660}');
    final cleaned = western.replaceAll(RegExp('[,٫]'), '.');
    return RegExp('[eE]').hasMatch(cleaned) ? null : tryParse(cleaned);
  }

  static Dec parse(String text) => tryParse(text) ?? (throw FormatException('رقم مش صالح', text));

  /// رقم من رد السيرفر (JSON). toString بترجّع أقصر كتابة للرقم، يعني نفس اللي بعته السيرفر.
  static Dec json(Object? value) => value == null ? zero : parse(value.toString());

  BigInt _at(int scale) => _units * BigInt.from(10).pow(scale - _scale);

  static int _max(int a, int b) => a > b ? a : b;

  Dec operator +(Dec o) {
    final s = _max(_scale, o._scale);
    return Dec._(_at(s) + o._at(s), s);
  }

  Dec operator -(Dec o) => this + -o;
  Dec operator -() => Dec._(-_units, _scale);
  Dec operator *(Dec o) => Dec._(_units * o._units, _scale + o._scale);

  /// أكبر عدد صحيح ≤ القسمة (للموجب) - عدد الحزم الكاملة بالعرض.
  Dec floorDiv(Dec o) {
    final s = _max(_scale, o._scale);
    return Dec._(_at(s) ~/ o._at(s), 0);
  }

  /// a × b ÷ c بتقريب واحد بالآخر.
  static Dec mulDivRound(Dec a, Dec b, Dec c, int places) {
    final product = a * b;
    final s = _max(product._scale, c._scale);
    return _divRound(product._at(s) * BigInt.from(10).pow(places), c._at(s), places);
  }

  static Dec _divRound(BigInt n, BigInt d, int places) {
    final negative = n.isNegative != d.isNegative;
    final an = n.abs(), ad = d.abs();
    final q = (an * BigInt.two + ad) ~/ (ad * BigInt.two); // النص بعيد عن الصفر = MidpointRounding.AwayFromZero
    return Dec._(negative ? -q : q, places);
  }

  Dec round(int places) => _scale <= places ? this : _divRound(_units, BigInt.from(10).pow(_scale - places), places);

  bool get isZero => _units == BigInt.zero;
  bool get isNegative => _units.isNegative;
  bool get isPositive => _units > BigInt.zero;
  Dec min(Dec o) => this <= o ? this : o;

  bool operator <(Dec o) => compareTo(o) < 0;
  bool operator <=(Dec o) => compareTo(o) <= 0;
  bool operator >(Dec o) => compareTo(o) > 0;
  bool operator >=(Dec o) => compareTo(o) >= 0;

  @override
  int compareTo(Dec o) {
    final s = _max(_scale, o._scale);
    return _at(s).compareTo(o._at(s));
  }

  @override
  bool operator ==(Object other) => other is Dec && compareTo(other) == 0;
  @override
  int get hashCode => toString().hashCode;

  String toFixed(int places) {
    final r = round(places)._at(places);
    final digits = r.abs().toString().padLeft(places + 1, '0');
    final cut = digits.length - places;
    return '${r.isNegative ? '-' : ''}${digits.substring(0, cut)}${places == 0 ? '' : '.${digits.substring(cut)}'}';
  }

  /// بلا أصفار زايدة: 2.500 ← 2.5
  @override
  String toString() {
    final text = toFixed(_scale);
    return _scale == 0 ? text : text.replaceFirst(RegExp(r'\.?0+$'), '');
  }

  /// للـJSON: رقم مش نص. مبالغ المحل (لحد 15 خانة) بترجع بنفس كتابتها بالضبط.
  num toJson() => num.parse(toString());

  /// مبلغ للعرض: 1,234.500
  String get money {
    final parts = toFixed(3).split('.');
    return '${parts[0].replaceAllMapped(RegExp(r'(\d)(?=(\d{3})+$)'), (m) => '${m[1]},')}.${parts[1]}';
  }
}

Dec sumDec(Iterable<Dec> values) => values.fold(Dec.zero, (a, b) => a + b);
