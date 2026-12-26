# SupermarketSystem.CustomerApp (Flutter)

تطبيق طلبات الزبائن - يتكلم مباشرة مع نفس باك إند SupermarketSystem.API.

## ✅ حالة الكود (تحدَّث 23/12/2026)

Flutter 3.47.5 stable موجود على جهاز التطوير بـ`%USERPROFILE%\flutter`:
- `flutter analyze` → صفر ملاحظات. `flutter test` → 22 ناجح (واختبار حي واحد بينتخطى لما الـAPI مش شغّال).
- `flutter build web --release` → ناجح.
- `android/` جاهز (الاسم "طلبات السوبرماركت"، الأيقونة، الإنترنت والموقع) بس **ما انبنى APK لسه**: Android SDK مش منزَّل.
- `ios/` مش موجود: بدّه جهاز Mac وXcode (`flutter create --platforms=ios .`).

## التشغيل

شغّل السيرفر أول (`run\1-api.bat`)، وبعدين `run\4-customer-app.bat` واختار:

| الخيار | وين بيشتغل | عنوان السيرفر |
|---|---|---|
| 1 | Chrome على نفس الكمبيوتر (http://localhost:5300) | `http://localhost:5000/api/v1` |
| 2 | محاكي أندرويد | `http://10.0.2.2:5000/api/v1` |
| 3 | تلفون أندرويد موصول USB (`adb reverse`، بلا إعداد شبكة) | `http://localhost:5000/api/v1` |

- **Chrome:** السيرفر بيقبل المتصفح من عناوين معروفة بس. قبل تشغيله:
  `set Cors__AdditionalOrigins__0=http://localhost:5300`.
- **الدخول** بكود تلغرام، فلازم البوت وسر الـWebhook مضبوطين بالسيرفر.
- الاختبارات: `run\12-customer-app-tests.bat`.

## تجهيز أندرويد (مرة وحدة)

1. نزّل Android Studio: `winget install Google.AndroidStudio`.
2. افتحه وكمّل المعالج بالإعدادات العادية (بينزّل الـSDK)، وبعدين SDK Manager ← SDK Tools ← **Android SDK Command-line Tools**.
3. اقرأ الرخص ووافق عليها: `flutter doctor --android-licenses`.
4. تلفون: خيارات المطوّر ← **USB debugging**، وصّله بالكيبل ووافق على الرسالة. أو اعمل محاكي من Device Manager.
5. `flutter doctor` لازم يعطي ✓ عند Android toolchain.

## نسخة للزبائن (APK)

```bash
flutter build apk --release --dart-define=API_BASE_URL=https://عنوان-السيرفر/api/v1
```

- لازم **https**: http مسموح بنسخة التجربة (debug) بس.
- النسخة حاليًا موقّعة بمفتاح التجربة. قبل النشر على المتجر لازم مفتاح توقيع خاص (بينحفظ برّا المستودع)، ومعرّف تطبيق نهائي بـ`android/app/build.gradle.kts`.

## المصاري

- كل سطر بيتقرّب لأقرب فلس زي السيرفر (`roundMoney`)، والمجموع مجموع الأسطر. السعر النهائي دايمًا من السيرفر.
- `placeOrder` بيبعت `clientRequestId`: نفس الطلب لو انعاد إرساله بينبعت بنفس الرقم؛ أي تغيير بالطلب أو نجاحه = رقم جديد.

## ما هو مبني فعليًا

- تسجيل دخول برقم الهاتف + كود تحقق عبر تلغرام (Deep Link لفتح البوت لو الرقم غير مربوط)
- اختيار فرع، تصفّح كتالوج (بحث + تصنيفات + pagination)
- سلة تسوّق محلية، خريطة مجانية (OpenStreetMap) لاختيار موقع التسليم
- تقديم طلب، متابعة حالته، تقييمه بعد التسليم
- عرض QR ثابت لهوية الزبون (يُمسح بالكاشير)
- رصيد نقاط الولاء، تقديم شكوى

## ما هو ناقص عمدًا (خارج نطاق هذه الدفعة)

- **تسجيل توكن FCM فعلي للإشعارات**: `CustomerService.registerDeviceToken()`
  موجود وجاهز بالكود، بس ما تم ربطه بـ`firebase_messaging` package فعليًا
  (يحتاج ملفات إعداد Firebase حقيقية - `google-services.json`/`GoogleService-Info.plist`
  - من Firebase Console، ما بقدر أولّدها بدون مشروع Firebase حقيقي).
- توطين (localization) رسمي - حاليًا نص عربي مباشر بالكود بلا `intl` ARB files.
