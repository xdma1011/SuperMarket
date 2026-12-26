# قاعدة البيانات: SQL Server أو PostgreSQL

كل محل بيختار **مرة وحدة** وقت أول تركيب وبيضل عليها. ما في نقل بيانات بين النوعين.

## تركيب محل جديد
1. ثبّت .NET SDK 10 وقاعدة البيانات: SQL Server (Express بكفي) **أو** PostgreSQL 18 فأحدث.
2. `git clone` ثم شغّل `setup.bat` - بيسألك: `1` SQL Server أو `2` PostgreSQL (محل قديم شغّال: اضغط Enter وما بيتغيّر شي)، وبعدها السيرفر واسم القاعدة والدخول.
3. بينشئ القاعدة والجداول، وبيحفظ الاختيار بـ`SupermarketSystem.API/appsettings.Local.json`.
4. `run-api.bat` ثم `bootstrap-admin.bat` لأول مستخدم.

`choose-database.bat` = نفس خطوة الاختيار لحالها.

## ملف `appsettings.Local.json`
- فيه نوع القاعدة، الاتصال (مع كلمة السر)، ومفتاح JWT خاص بهالمحل. **مش بـgit**، فالتحديث (`git pull`) ما بيمسه، وما بينتسخ مع `dotnet publish`.
- **خذ منه نسخة** مع النسخ الاحتياطية. إذا ضاع: شغّل `choose-database.bat` واختار **نفس النوع ونفس القاعدة** (بيانات القاعدة بتضل، بس المستخدمين بيرجعوا يسجلوا دخول).
- متغيّرات البيئة (`Database__Provider`، `ConnectionStrings__DefaultConnection`، `Jwt__SigningKey`) بتغلبه.
- **بلا هالملف** المشروع بيشتغل SQL Server من `appsettings.json` زي قبل (التركيب الموجود ما بيتغيّر).
- مسح المجلد (مثلًا `clone-and-setup.bat`) بيمسح الملف معه.

## بعد كل تحديث
`update-database.bat` - بيطبّق Migrations النوع المختار.

## للمطوّر: أي تغيير بالجداول = Migration لكل قاعدة
```
# SQL Server
dotnet ef migrations add <Name> --project SupermarketSystem.Infrastructure --startup-project SupermarketSystem.API
# PostgreSQL
set Database__Provider=PostgreSql
dotnet ef migrations add <Name> --project SupermarketSystem.Infrastructure.PostgreSql --startup-project SupermarketSystem.API
```
(على جهاز فيه `appsettings.Local.json` حدّد `Database__Provider` بالأمرين.)

- SQL يدوي جديد = نسختين (`DependencyInjection.AddDatabaseSpecificServices`).
- جدول جديد فيه `RowVersion` على PostgreSQL محتاج trigger بالـMigration (اختبار `PostgresSchemaTests` بيمسكها).
- الاختبارات على التنتين: `INTEGRATION_TEST_PROVIDER=PostgreSql` + `INTEGRATION_TEST_CONNECTION_STRING` (قاعدة اسمها فيها `test`).
- النسخ الاحتياطي على PostgreSQL بـ`pg_dump` (صيغة custom، بترجع بـ`pg_restore`)، والملف على جهاز الـAPI.
