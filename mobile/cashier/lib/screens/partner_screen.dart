import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:spkt_core/spkt_core.dart';

import '../src/cashier_store.dart';
import 'void_screen.dart' show ChoicePill;

enum _Method { password, telegram, card }

/// سحب شريك من الصندوق: الشريك بيثبت هويته بنفسه، والكاشير داخل بحسابه هو. بنت بس.
class PartnerScreen extends StatefulWidget {
  final CashierStore store;
  const PartnerScreen({super.key, required this.store});
  @override
  State<PartnerScreen> createState() => _PartnerScreenState();
}

class _PartnerScreenState extends State<PartnerScreen> {
  final _amount = TextEditingController(), _notes = TextEditingController(), _user = TextEditingController();
  final _password = TextEditingController(), _code = TextEditingController(), _card = TextEditingController();
  Map<String, dynamic>? _options;
  _Method _method = _Method.password;
  String? _partnerId;
  bool _busy = false;
  (String, BannerKind)? _message;
  Map<String, dynamic>? _done;

  /// ثابت لحد ما ينجح السحب: كبسة تانية أو محاولة بعد انقطاع ما بتسحب مرتين.
  String _requestId = newRequestId();

  /// الكود مربوط بمبلغه: (التحدي، المبلغ، اسم الشريك).
  (String, Dec, String)? _otp;

  @override
  void dispose() {
    for (final c in [_amount, _notes, _user, _password, _code, _card]) {
      c.dispose();
    }
    super.dispose();
  }

  void _say(String text) => setState(() => _message = (text, BannerKind.error));

  Future<void> _run(Future<void> Function() work) async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _message = null;
    });
    try {
      await work();
    } catch (e) {
      _message = (errorText(e), BannerKind.error);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  List<dynamic> get _partners => _options?['otpPartners'] ?? const [];

  Future<void> _start() => _run(() async {
        _done = null;
        _options = await widget.store.api.get('/partner-withdrawals/verification-options', {'branchId': widget.store.branchId});
        if (_partners.every((p) => p['partnerId'] != _partnerId)) _partnerId = _partners.firstOrNull?['partnerId'];
        if (!_allowed(_method)) _method = _Method.password;
      });

  bool _allowed(_Method m) => switch (m) { _Method.password => true, _Method.telegram => _options?['telegramOtpEnabled'] == true, _Method.card => _options?['barcodeEnabled'] == true };

  Dec? _readAmount() {
    final a = Dec.tryParseInput(_amount.text)?.round(3);
    if (a != null && a.isPositive) return a;
    _say('المبلغ لازم يكون رقم أكبر من صفر.');
    return null;
  }

  /// أرقام بس: الهندية بتتحوّل، وأي مسافة من الماسح بتنشال.
  static String _digits(String s) => s.replaceAllMapped(RegExp('[٠-٩]'), (m) => '${m[0]!.codeUnitAt(0) - 0x660}').replaceAll(RegExp('[^0-9]'), '');

  Future<void> _sendCode() async {
    final amount = _readAmount();
    if (amount == null) return;
    final partner = _partners.where((p) => p['partnerId'] == _partnerId).firstOrNull;
    if (partner == null) return _say('اختار الشريك.');
    await _run(() async {
      final r = await widget.store.api.post('/partner-withdrawals/otp', {'branchId': widget.store.branchId, 'partnerId': partner['partnerId'], 'amount': amount.toJson()});
      _otp = (r['challengeId'], amount, partner['fullName']);
      _code.clear();
      _message = ('انبعت كود لـ${partner['fullName']} على تلغرام لسحب ${amount.money} د.أ. صالح 5 دقايق.', BannerKind.success);
    });
  }

  Future<void> _submit() async {
    if (_busy) return;
    final amount = _readAmount();
    if (amount == null) return;
    String? username, password, challenge, code, barcode;
    switch (_method) {
      case _Method.password:
        username = _user.text.trim();
        password = _password.text;
        if (username.isEmpty || password.isEmpty) return _say('اكتب اسم المستخدم وكلمة السر تبع الشريك.');
      case _Method.telegram:
        final otp = _otp;
        if (otp == null) return _say('اكبس "ابعت كود" أول.');
        if (otp.$2 != amount) return _say('الكود انطلب لسحب ${otp.$2.money} د.أ. رجّع المبلغ أو اطلب كود جديد.');
        challenge = otp.$1;
        code = _digits(_code.text);
        if (code.length != 6) return _say('اكتب الكود (6 أرقام) اللي وصل على تلغرام الشريك.');
      case _Method.card:
        barcode = _digits(_card.text);
        if (barcode.isEmpty) return _say('امسح كرت الشريك.');
    }
    if (!await askYesNo(context, title: 'سحب ${amount.money} د.أ من الصندوق؟', body: 'بينقص من المتوقّع بالتقفيل، وبيوصل تنبيه لصاحب المحل.', yes: 'اسحب', yesKey: const Key('confirmWithdrawal')) || !mounted) return;
    await _run(() async {
      final notes = _notes.text.trim();
      try {
        final r = await widget.store.api.post('/partner-withdrawals/verified', {
          'branchId': widget.store.branchId, 'username': username, 'password': password, 'amount': amount.toJson(), 'notes': notes.isEmpty ? null : notes, //
          'clientRequestId': _requestId, 'otpChallengeId': challenge, 'otpCode': code, 'barcode': barcode,
        });
        _done = r;
        _requestId = newRequestId();
        _otp = null;
        _amount.clear();
        _notes.clear();
        _user.clear();
        _code.clear();
        _options = null;
        _method = _Method.password;
      } finally {
        // سر الشريك ما بيضل على شاشة الكاشير، نجح أو فشل.
        _password.clear();
        _card.clear();
      }
    });
  }

  @override
  Widget build(BuildContext context) => Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 620),
          child: ListView(padding: const EdgeInsets.all(16), children: [
            if (_done != null) ...[_success(_done!), const SizedBox(height: 12)],
            if (_message != null) ...[MessageBanner(_message!.$1, kind: _message!.$2), const SizedBox(height: 12)],
            if (_busy) const Padding(padding: EdgeInsets.only(bottom: 12), child: LinearProgressIndicator()),
            _options == null ? _intro() : _form(),
          ]),
        ),
      );

  Widget _success(Map<String, dynamic> r) => HeroCard(
        label: '${r['partnerName']} سحب من الصندوق',
        value: Dec.json(r['amount']).money,
        colors: HeroCard.good,
        badge: r['wasReplay'] == true ? const Pill('مسجّل من المحاولة اللي قبل', tone: Tone.amber) : null,
        footer: HeroFacts([('رصيده بعد السحب', Dec.json(r['newBalance']).money)]),
      );

  Widget _intro() => Panel(
        padding: const EdgeInsets.all(20),
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          const Padding(
              padding: EdgeInsets.symmetric(vertical: 12),
              child: EmptyState(icon: Icons.handshake_outlined, title: 'سحب شريك', message: 'الشريك بيثبت هويته بنفسه، والمبلغ بيطلع من الصندوق. لازم نت.')),
          FilledButton.icon(key: const Key('startWithdrawal'), onPressed: _busy ? null : _start, icon: const Icon(Icons.lock_open_outlined), label: Text(_done == null ? 'ابدأ السحب' : 'سحب تاني')),
        ]),
      );

  Widget _form() => Panel(
        padding: const EdgeInsets.all(20),
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          TextField(
              key: const Key('withdrawalAmount'),
              controller: _amount,
              keyboardType: const TextInputType.numberWithOptions(decimal: true),
              style: const TextStyle(fontSize: 24, fontWeight: FontWeight.w700),
              decoration: const InputDecoration(labelText: 'المبلغ', suffixText: 'د.أ', prefixIcon: Icon(Icons.payments_outlined))),
          const SectionTitle('كيف بيثبت الشريك هويته؟'),
          const SizedBox(height: 8),
          Wrap(spacing: 8, runSpacing: 8, children: [
            for (final (m, title, icon) in const [
              (_Method.password, 'يوزر وكلمة سر', Icons.password),
              (_Method.telegram, 'كود تلغرام', Icons.send_outlined),
              (_Method.card, 'كرت الشريك', Icons.badge_outlined),
            ])
              if (_allowed(m))
                ChoicePill(title, icon: icon, selected: _method == m, onTap: () {
                  setState(() {
                    _method = m;
                    _message = null;
                  });
                }),
          ]),
          const SizedBox(height: 14),
          ...switch (_method) { _Method.password => _passwordFields(), _Method.telegram => _telegramFields(), _Method.card => _cardFields() },
          const SizedBox(height: 12),
          TextField(key: const Key('withdrawalNotes'), controller: _notes, decoration: const InputDecoration(labelText: 'ملاحظة (اختياري)', prefixIcon: Icon(Icons.edit_note))),
          const SizedBox(height: 20),
          FilledButton(key: const Key('submitWithdrawal'), onPressed: _busy ? null : _submit, child: const Text('اسحب من الصندوق')),
          TextButton(onPressed: _busy ? null : _start, child: const Text('حدّث طرق التحقق')),
        ]),
      );

  List<Widget> _passwordFields() => [
        TextField(key: const Key('partnerUser'), controller: _user, autocorrect: false, decoration: const InputDecoration(labelText: 'اسم مستخدم الشريك', prefixIcon: Icon(Icons.person_outline))),
        const SizedBox(height: 12),
        TextField(key: const Key('partnerPassword'), controller: _password, obscureText: true, onSubmitted: (_) => _submit(), decoration: const InputDecoration(labelText: 'كلمة سر الشريك', prefixIcon: Icon(Icons.lock_outline))),
      ];

  List<Widget> _telegramFields() => _partners.isEmpty
      ? const [MessageBanner('ما في شريك رقمه مربوط ببوت تلغرام. الرقم بينكتب من صفحة الشركاء، والشريك لازم يفتح البوت ويشارك رقمه.', kind: BannerKind.warning)]
      : [
          Wrap(spacing: 8, runSpacing: 8, children: [
            for (final p in _partners)
              ChoicePill(p['fullName'], selected: _partnerId == p['partnerId'], onTap: () {
                setState(() {
                  // كود شريك ما بينفع لغيره.
                  if (_partnerId != p['partnerId']) _otp = null;
                  _partnerId = p['partnerId'];
                });
              }),
          ]),
          const SizedBox(height: 10),
          OutlinedButton.icon(key: const Key('sendCode'), onPressed: _busy ? null : _sendCode, icon: const Icon(Icons.send_outlined, size: 20), label: Text(_otp == null ? 'ابعت كود' : 'ابعت كود جديد')),
          if (_otp != null) ...[
            const SizedBox(height: 12),
            TextField(
                key: const Key('otpCode'),
                controller: _code,
                keyboardType: TextInputType.number,
                textDirection: TextDirection.ltr,
                textAlign: TextAlign.center,
                inputFormatters: [LengthLimitingTextInputFormatter(6)],
                onSubmitted: (_) => _submit(),
                style: const TextStyle(fontSize: 24, letterSpacing: 8, fontWeight: FontWeight.w700),
                decoration: InputDecoration(labelText: 'الكود اللي وصل لـ${_otp!.$3}')),
          ],
        ];

  List<Widget> _cardFields() => [
        TextField(
            key: const Key('partnerCard'),
            controller: _card,
            obscureText: true,
            autofocus: true,
            onSubmitted: (_) => _submit(),
            decoration: const InputDecoration(labelText: 'امسح كرت الشريك', prefixIcon: Icon(Icons.qr_code_scanner))),
      ];
}
