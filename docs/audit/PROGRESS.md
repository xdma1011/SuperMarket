# وين وصلنا - التدقيق المالي وباقي المراحل (آخر تحديث: 25/12/2026)

**عشان نكمّل:** افتح Claude Code بمجلد المشروع واكتب: `كمّل من docs/audit/PROGRESS.md`

## الحالة
| المرحلة | الحالة |
|---|---|
| 1. التدقيق المالي | القراءة والتجارب خلصوا تقريبًا، **التقرير لسا ما انكتب** |
| 2. تدقيق الأداء | ما بلّش |
| 3. تدقيق تطبيق الزبائن | ما بلّش (حساباته المالية انقرت بس) |
| 4. تطبيقات Flutter (مدير + كاشير) | ما بلّش. موجودين أصلًا بـ`mobile/`: بنكمّل عليهم مش من الصفر |
| 5. الاختبار | ما بلّش |
| 6. المطابقة النهائية بين التطبيقات | ما بلّش |

التقارير المطلوبة 7، والجاهز 0.

## قواعد المستخدم (سارية لكل المراحل)
- ممنوع تعديل كود الإنتاج أو القاعدة أو Migrations بمراحل التدقيق (1-3 و6). كتابة كود بس بالمرحلة 4 وبتطبيقات Flutter، بلا نقل منطق مالي لها.
- الانتقال من مرحلة للي بعدها لحاله بلا انتظار، وبالترتيب، وما بتنحسب مرحلة خالصة قبل فحص كل عناصرها وتوثيق اللي تعذّر.
- تقرير مستقل لكل واحد: 1 مالي، 2 أداء، 3 تطبيق الزبائن، 4 Flutter مدير، 5 Flutter كاشير، 6 نتائج الاختبارات، 7 المطابقة النهائية.
- كل ملاحظة: ملف وسطر، مثال، متوقع، فعلي، أثر مالي، خطورة. ونفرّق بين خلل مؤكد وميزة ناقصة وقرار تصميم (CLAUDE.md §5.2-5.4). ممنوع نقول "انفحص" عن إشي انقرا بس.

## نتائج التشغيل (نسخة معزولة، PostgreSQL 18 مؤقت)
- اختبارات الباك إند الموجودة: 579 نجحوا، 0 فشل (قبل إضافة تجارب التدقيق).
- 4 محاكاات عشوائية بحساب مستقل: المبيعات، التكلفة، المصاريف، التلف، صافي الربح، المخزون، ديون الزبائن والموردين طابقت بالأربعة. كاش التقفيل طابق بثنتين (11 و44)؛ بـ22 و33 التجربة وقفت عند التقفيل قبل ما تقارن: دفعات الموردين خلّت كاش الدرج بالسالب، والمعدود السالب مرفوض (عيب بالتجربة مش بالنظام؛ الحل: نبلّش برصيد كاش كافي).
- Flutter: `core` 5 و`admin` 3 نجحوا. `cashier` و`CustomerApp`: ما طلعت نتيجة (الملف فاضي، غالبًا انتهى وقتهم) - لازم ينعادوا.
- ما انشغل: SQL Server (مش شغّال على الجهاز)، Angular، `CashierHeadlessTests`، شاشات WPF.

## مشاكل مؤكدة بالتجربة (الملفات تحت `SupermarketSystem.Application/`)
| رمز | المشكلة | متوقع / فعلي | المكان |
|---|---|---|---|
| E1 | موظف رجّع بضاعة انخصمت من راتبه: كل راتب أو سلفة بعدها مرفوض | 201 / 422 | `Employees/EmployeeHandlers.cs:301` |
| S1 | بيعة أوفلاين قبل عدّ الجرد وصلت بعد الاعتماد: خصم مرتين + عجز وهمي | رصيد 7 / 4، ربح 9 / 3 | `Inventory/RecordStocktakeCount/RecordStocktakeCountCommand.cs:84`، `Inventory/ApproveStocktake/ApproveStocktakeCommand.cs:127` |
| F1 | رأس مال انحط بالدرج ما بيدخل بالمتوقع | فرق 0 / 200 | `Finance/CreateCapitalTransaction/CreateCapitalTransactionCommand.cs:118` |
| C1 | الفكة الثابتة بالدرج: ما في مكان يسجّلها (الأنواع DrawerOpen وPayIn موجودة وما حدا بيكتبها) | فرق 0 / 50 كل وردية | `CashManagement/CompleteCashClosing/CompleteCashClosingCommand.cs:349,445` |
| T1 | بضاعة بالطريق بين فرعين برّا قيمة المخزون | 20 / 12 | `Reporting/GetCurrentCapitalValue/GetCurrentCapitalValueQuery.cs:66` |
| T2 | نفس طلب النقل مرتين بيتنفّذ مرتين (بلا مفتاح تكرار) | 6 / 2 | `Inventory/CreateStockTransfer/CreateStockTransferCommand.cs:230` |
| P10 | بيع قبل وصول البضاعة: التكلفة ما بتتصحح بعد الشراء | تكلفة 82 / 22 | تكلفة مجمّدة وقت البيع (قرار تصميم أثره كبير) |
| P6 | تقسيم الصنف على سطرين بيتخطى سقف العرض | 5.000 / 4.000 | `Sales/CompleteSale/CompleteSaleCommand.cs:603` |
| P6b | خصم 10% سطر + 10% فاتورة بيتخطى حد 10% | مرفوض / 201 | `Sales/CompleteSale/CompleteSaleCommand.cs` |
| A1 | إعادة نفس السحب بالتكلفة بعد نجاحه بترجّع خطأ لو الدفعة خلصت | نفس النتيجة / 422 | `Sales/AtCostWithdrawal/AtCostWithdrawal.cs:265` |
| O1 | السحب بالتكلفة بيختار دفعة منتهية الصلاحية بلا أي تنبيه بالتجربة | NEW / OLD | `AtCostWithdrawal.cs:142`، ونفس الترتيب بـ`Ordering/CompleteOrder/CompleteOrderCommand.cs:127` (بالقراءة) |
| W1 | حد مراجعة التلف بيجمع كل الفروع (الضيافة نفس الشرط، بالقراءة) | لا / نعم | `Inventory/RecordWasteIssue/RecordWasteIssueCommand.cs:149` |
| R1 | تقرير المرتجعات بيجمع حبة مع كرتونة | 13 / 2 | `Reporting/GetReturnFrequencyByProduct/GetReturnFrequencyByProductQuery.cs:57` |
| R2 | الأصناف الراكدة: سطر لكل دفعة | 1 / 2 | `Reporting/GetStagnantProducts/GetStagnantProductsQuery.cs:67` |
| R3 | صنف عمره ما وصل ما بيطلع بإعادة الطلب | 1 / 0 | `Reporting/GetReorderNeededProducts/GetReorderNeededProductsQuery.cs:39` |
| P2 | إجمالي الشراء بأربع خانات (0.3703) والدفع بثلاث | 0.370 / 0.3703 | `Purchasing/CompletePurchaseInvoice/CompletePurchaseInvoiceCommand.cs` |
| P12 | ما في طريقة تصحّح مصروف انكتب غلط | مسار تصحيح / 400 | `Finance/CreateExpense/` (ميزة ناقصة) |
| M1 | مرتجع اليوم بينزّل ربح الشهر الماضي | 20 / 10 | `Finance/GetMonthlyProfitStatement/GetMonthlyProfitStatementQuery.cs:121` (تصميم، بلا قفل فترات) |

بالقراءة بس: سلة تطبيق الزبائن ومعاينة الكوبون بيحسبوا السعر × الكمية بلا العروض، فممكن يختلفوا عن السيرفر. تقفيلتين بنفس اللحظة: وحدة انرفضت 409 (سليم).

## الخطوة الجاية
1. تعاد: محاكاة 22 و33، واختبارات Flutter للكاشير والزبائن.
2. باقي قراءة قليل بالمرحلة 1: `PreparedOrders`، `PartnerCashierVerification`، صفحات الربح والشركاء بلوحة الإدارة.
3. كتابة `docs/audit/01-FINANCIAL-AUDIT.md`، ثم المرحلة 2 لحالها.

## كيف ينعاد التشغيل
- `evidence/Probes.cs.txt` = تجارب التدقيق (بتنحط بنسخة من المشروع برّا المستودع، تحت `SupermarketSystem.IntegrationTests/AuditProbe/Probes.cs`)، و`evidence/shard.sh.txt` = تشغيلها، و`evidence/results.txt` = نتائج التشغيلتين الأخيرتين. نتائج التشغيلة الأولى بالجدول فوق بس.
- النسخة المؤقتة: `C:\Users\User\AppData\Local\Temp\claude\s\466977762080\scratchpad` (`repo` نسخة الكود، `pg\data` القاعدة، بورت 55432، مستخدم `audit`). بعد إعادة تشغيل الجهاز القاعدة المؤقتة بدها `pg_ctl start`، وإذا المجلد انمسح بينعمل من جديد.
- Flutter على `C:\Users\User\flutter`. ناقص: Android SDK وJava، فما في APK.
