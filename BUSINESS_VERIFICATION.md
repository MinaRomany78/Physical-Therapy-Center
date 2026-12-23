# نتائج التنفيذ والتحقق — 2026-12-22

## النتيجة وحدودها

نُفذ التحليل، ومصفوفة السيناريوهات، وزرع البيانات فعلياً، وإعادة تشغيله، والتحقق من العلاقات والمال والصلاحيات وواجهات Angular. الهدف **ملف SQLite محلي معزول** في `.demo/egyptian-clinic-v3-20261222-20261222/clinic-demo.db`، وبيئة `Development`. لم يُستخدم اتصال SQL Server البعيد، ولم تُحذف بيانات أعمال أو تعاد تهيئة قاعدة قائمة. لا تدعي هذه النتائج اختبار نشر الإنتاج أو جميع الاحتمالات الممكنة.

المرساة 2026-12-22 الساعة 13:00 بالقاهرة. أول موعد محفوظ 2026-03-29 07:00 UTC، وآخر موعد 2027-02-20 09:00 UTC؛ يشمل العرض أشهر مارس–ديسمبر ثم يناير وفبراير وحد السنة. يوجد **56 موعداً اليوم**، مع تاريخ سابق ومواعيد مستقبلية ومراجعات وديون فعلية.

## الأعداد الفعلية المنشأة

الأعداد التالية delta عن baseline النموذج، وليست أرقاماً افتراضية أو عدد صفوف صفحة واحدة. معرفات السجلات وقصصها في [manifest.json](DemoData/egyptian-clinic-v3-20261222-20261222/manifest.json).

| السجل | المنشأ |
|---|---:|
| Patients | 120 |
| حسابات أطباء Doctor | 8 |
| حسابات Senior | 2 |
| حسابات Receptionist | 2 |
| Ceo / Admin / Owner | 1 لكل دور |
| حساب Patient لاختبار الصلاحية فقط | 1 إضافي بلا Patient سريري |
| AspNetUsers / memberships | 136 لكل منهما، تشمل هويات المرضى |
| Rooms | 6، منها غرفة غير فعالة |
| DoctorSchedules | 60 نافذة أسبوعية |
| InsuranceCompanies / InsuranceDetails | 3 / 41 |
| Appointments | 1,080 |
| Assessments | 107 |
| TreatmentPlans / TreatmentCourseAgreements | 105 / 105 |
| TreatmentPlanSessions | 1,130 |
| TreatmentSessionRecords | 616؛ الملاحظات الحديثة هنا، وليس SessionNotes القديم |
| BookingBatches | 217 |
| Invoices / Payments | 1,188 / 778 |
| ReassessmentRequests / ReAssessments | 13 / 7 |
| InsuranceClaims | 211 |
| InsuranceClaimSubmissions / InsuranceChequeReceipts | 9 / 9 |
| AppointmentScheduleChanges | 18 |
| InboxNotifications | 1,260 |

لم تزرع الأداة absences أو ملفات تأمين أو OTP أو ReceptionDayReviews مصطنعة. هذه المسارات اختبرت، حيث يوجد اختبار منفذ، في قواعد fixtures منفصلة؛ لا تخلط تغطية اختبارها بوجودها في العرض. التوزيع الحالي يمول الخدمات لدى شركة واحدة، مع شركتين فعالتين بلا خدمات بعد، لعرض الحالة الصفرية أيضاً.

توزيع حالات الموعد: Pending **342**، Completed **716**، Cancelled **11**، NoShow **7**، InProgress **4**. الأخير يشمل التقييم الجاري والانتقالات السريرية الثلاثة، وليس أربعة أطباء يعالجون بالضرورة. المراجعات: Requested **3**، InReview **2**، Completed **7**، Cancelled **1**. يوجد **28** خطة استنفدت جلساتها السريرية، منها كل القصص الـ25 المحددة مسبقاً للكورس المنتهي؛ تبقى StatusPlan كما يعرفها التطبيق.

مجموع مقبوض المريض الفعلي **EGP 172,254.59**، ومقبوض شركات التأمين **EGP 23,124.97**. إيصالات التقييم القديمة قد تحمل `PayerType=NULL` وتعد مقبوض مريض وفق دالة التطبيق؛ لذلك لم تستبعد من المجموع. هذه ليست قيمة الفواتير أو الدخل المستحق؛ راجع [data-summary.json](DemoData/egyptian-clinic-v3-20261222-20261222/data-summary.json).

## الفحوص المنفذة

| الدليل | النتيجة | ما يثبته |
|---|---|---|
| Backend baseline | 297/297 PASS | خط أساس قبل تعديل الساعة |
| Backend final | **298/298 PASS**، 0 skipped | relational/service وHTTP/TestServer وIdentity/JWT ورفض/تزامن وحدود وتوليد migration SQL حسب كل اختبار |
| Frontend baseline | **535/535 PASS**، 69 ملفاً | مجموعة Angular الحالية؛ ليست 535 جلسة متصفح مع قاعدة العرض |
| `npm run build` | PASS | production build؛ تحذيرات CSS budgets موجودة |
| `npm run build -- --configuration demo` | PASS | إعداد الواجهة المحلي؛ لم يتغير الاتصال الافتراضي |
| ClinicDemo build | PASS | الأداة تستخدم .NET 10 وموفر الاختبارات الموجود |
| فحوص dataset/API/replay | **62 PASS + 2 LIMITATION** | تفاصيل الفحوص الـ64 في manifest |
| حراس الهدف | **3/3 PASS** | رفض Production قبل إنشاء dataset؛ رفض ملف بلا marker بلا تغيير bytes؛ رفض marker مختلف |
| فحوص متصفح حقيقية | **30/30 PASS** | Chrome، English/light 1366×900 وArabic/dark/touch 390×844، API محلي حقيقي |

تحذيرات NU1902/NU1903 لتبعيات Identity 10.0.2 ظهرت في build/test الحالي؛ لم تُحدَّث حزم الإنتاج ضمن تدقيق الأعمال. لا تتحول التحذيرات إلى فشل اختبار، ولا تعني نتيجة build اعتماداً أمنياً للحزم.

## نطاق المتصفح الحقيقي

تسجيل دخول من نموذج Angular نفسه لأدوار Receptionist وSenior وDoctor وCeo، بمستخدمين فعليين وJWT من Login. لا mocked business API ولا بيانات مصطنعة في response. شملت القراءات:

- استقبال: dashboard، المرضى والبحث بهاتف اصطناعي فريد، جدول اليوم، شاشة الحجز والحسابات.
- Senior: dashboard ومهامه الحالية والتقييمات والمراجعات المعروضة له.
- Doctor: dashboard بمواعيد الطبيب المعين الذي لديه علاج جار اليوم.
- CEO: overview، قائمة شركات التأمين وفتح الحساب/شهر الخدمة، إدارة الشركات، الموظفون والتقارير الافتراضية. تغيير page size الموظفين إلى 10 ثم الصفحة الثانية جلب سجلات فعلية مختلفة في اللغتين.

لم يرصد horizontal overflow أو page errors أو فشل طلبات الأعمال للصفحات المقاسة. لا يعني ذلك فحص كل dialog وكل حجم شاشة أو تنفيذ كل فعل مالي من المتصفح. لم تنفذ browser writes إلى الأعمال؛ مسارات الكتابة أنشئت عبر خدمات التطبيق في seed، والكتابات/التسليم بين الأدوار واختبارات HTTP منفذة في fixtures موثقة بأسمائها. الواجهة الحالية للمرضى تعرض القائمة المجمعة وتبحثها؛ لا ندعي وجود paginator غير معروض فيها.

نتائج الطلبات وstatus والأدوار واللغات والصفوف في [browser-verification.json](DemoData/egyptian-clinic-v3-20261222-20261222/browser-verification.json). الصور الفعلية محفوظة محلياً في frontend `tmp/business-demo-browser/`. حُجب نقل SignalR والطلبات الخارجية في سياق المتصفح؛ لذلك لا تدعي هذه التجربة تحقق WebSocket/SMTP/Google. المجموعة الأصلية تختبر realtime محلياً في fixtures منفصلة حيث يظهر اسم الاختبار.

## التكرارية وسلامة المال

إعادة الأمر نفسه بعد الإنشاء وبعد فحوص المتصفح أبقت بصمة بيانات الأعمال:

```text
50E280A5E8EFB6CE0F90D3C317356E2490FB0A58C8A54C4B07EC1D86C1F10DF6
```

فحص `SEED-OWNED-IDS` قارن مجموعات معرفات السجلات المملوكة مباشرة بالـmanifest، و`SEED-REPLAY` قارن قيم صفوفها الكاملة؛ لا يكتفيان بعدّ إجمالي داخل نطاق 800–1500. معلومات كلمة المرور/مفاتيح JWT لا تدخل البصمة أو المرفقات. صفوف نموذج Identity الأساسية منفصلة في baseline، ولم تعدل بيانات أعمال خارج namespace.

الإشعارات الموجهة إلى مستخدمي العرض عددها 1,242 في manifest الرئيسي. أنشأت الخدمات أيضاً **18 إشعاراً** عن نفس أحداث العرض للمسؤول المضمن في النموذج. تتبعها [supplementary-manifest.json](DemoData/egyptian-clinic-v3-20261222-20261222/supplementary-manifest.json) بالصفوف الكاملة ومفاتيح المصدر، مع مفاتيح عضويات Identity المركبة الـ136. مقارنة تصديرين متتاليين أثبتت بقاء snapshot الإضافية مطابقة؛ `SEED-SUPPLEMENTARY-RECORDS` PASS. البصمة أعلاه خاصة بالـmanifest الرئيسي؛ لا ننسب إليها الصفوف الإضافية التي تحققت بالمقارنة المستقلة.

نُفذ `foreign_key_check` بلا مراجع مكسورة و`integrity_check=ok`. تطابقت completed counters، splitting patient/insurer، توزيع القروش، مجموع فواتير Package واتفاقاتها، قبض كل طرف، حدود الفاتورة، تواريخ الدفع والتسليم والمطالبات، ومجموع تخصيصات كل شيك. لا توجد جلسات مستقبلية مكتملة، أو دفع قبل إصدار فاتورته أو بعد المرساة. لا توجد صراعات موارد عادية أو تجاوزات ساعات/تكرار أسبوعي في العرض. الإلغاء ثم إعادة الحجز أعاد رقم الجلسة والفاتورة، وNoShow احتفظ برقمه واستعمل الحجز التالي رقماً مختلفاً.

## السيناريوهات وقابلية التتبع

[BUSINESS_SCENARIOS.csv](BUSINESS_SCENARIOS.csv) يحتوي **433 صفاً بمعرفات فريدة**:

- 298 نتيجة اختبار backend منفذة، مع اسم الاختبار/المعاملات وموضع مصدره ونتيجته.
- 25 سيناريو بيانات ربطت سجلات العرض بالخطوات والمعرفات الفعلية.
- 64 فحص بيانات/API/replay، و30 فحص متصفح، و3 فحوص حراس.
- 12 حالة فجوة/ميزة غير مدعومة أو غير متحققة، مسماة صراحة.
- فحص مستقل للسجلات الإضافية وعضويات Identity ومقارنة snapshot.

المحصلة: **418 PASS**، **2 LIMITATION**، **1 إعداد منفذ بلا assertion مستقل** (`REA-CANCELLED`)، **4 غير مدعومة ولم تنفذ**، **8 لم تنفذ ضمن نطاقها المطلوب**. هذه الصفوف تتداخل في أدلتها، فلا تعني 418 دورة عمل تجارية مستقلة أو تغطية كاملة. نتائج summary القابلة لإعادة التوليد في [executed-evidence.json](DemoData/egyptian-clinic-v3-20261222-20261222/executed-evidence.json).

جرد [source-inventory.json](DemoData/egyptian-clinic-v3-20261222-20261222/source-inventory.json) يسرد controllers والكيانات وتهيئات EF و**23 migration**. جرد [api-permissions.csv](DemoData/egyptian-clinic-v3-20261222-20261222/api-permissions.csv) يغطي كل endpoints التي يصفها API Explorer. القيود الديناميكية فوق صلاحيات الجرد موضحة في التحليل ومصفوفة الأدوار.

## المشكلات المؤكدة والقيود المتبقية

1. **تم إصلاح مرجع الساعة في availability**: `WorkingTimeConflicts` كان يقرأ System UTC رغم حقن ساعة العيادة لبقية BookingService. اختبار regression يعيد حالة تاريخية مسموحة بالنسبة لساعة العيادة، ثم يحركها ليثبت رفض الحجز الماضي. عدلت مواعيد إعداد fixtures التي كانت تستخدم تاريخ الجهاز مع ساعة ثابتة، دون إضعاف assertions التجارية. الإنتاج الافتراضي يستمر باستخدام الساعة الحقيقية.
2. **فشل محلي مؤكد، محدود بالموفر**: GET لتقريري CEO `activity` و`workload` أعاد **500** تحت SQLite؛ كلاهما يستخدم `EF.Functions.DateDiffSecond`. هذا LIMITATION، لا PASS ولا إثبات فشل SQL Server. overview والتقارير المالية الأربعة نجحت HTTP 200 على البيانات الفعلية.
3. **ساعات legacy غير موحدة**: بعض أختام الدفع والتقييم والمراجعات تقرأ UtcNow مباشرة. interceptor محلي للأداة صحح وقت إنشاء البيانات التاريخية فقط؛ لا ندعي إصلاح كل ساعة إنتاج أو محاكاة تاريخ كامل عبر proxy.
4. **اختلافات الأدوار والفجوات التجارية**: Owner في حارس الواجهة، SuperAdmin غير المزروع، بوابة المريض الجزئية، غياب Scheduled لإعادة التقييم، وغياب refund/expiry/discharge automation؛ أدلة الكود وتصنيفها في التحليل، وليست اختبارات نجاح متخيلة.
5. **المخطط والتزامن على SQL Server**: توليد SQL والاختبارات العلائقية المحلية نجحت؛ لم تنفذ migrations أو سباقات SQL Server فعلية. لم يتوفر خادم SQL محلي مؤكد العزل، ولم تستعمل قاعدة الاستضافة بديلاً.
6. **نطاق العرض**: نفذ إعداد 120 مريضاً والمرساة والبذرة المسجلتين فقط؛ قبول معاملات أخرى لا يعني اختبار جميع تواريخ المرساة أو الأحجام. لا ملفات تأمين مرفوعة ولا absences مزروعة؛ توجد اختبارات منفصلة لهما. screenshots في حجمين ولغتين، وليست مصفوفة كل الأجهزة. لا نقل خارجي أو اختبار مزود دفع/SMTP/Google، ولا تحقق SignalR عبر proxy HTTP.

رفضت فحوص البناء الأولى للبيانات نسختي v1/v2 بسبب أخطاء التواريخ المذكورة في [DEMO_DATA.md](DEMO_DATA.md)، وأصلح مولد البيانات قبل إنشاء v3. قواعدهما محفوظة محلياً معزولة؛ لم تحول نتائج الفشل إلى PASS أو تحذفها. ملفاتها التشخيصية في `.tools/business-audit/rejected-v1-manifest.json` و`rejected-v2-manifest.json`؛ نتائج التسليم أعلاه تخص v3 فقط.

## إعادة التنفيذ

الملفات التنفيذية المعدلة محدودة: `BookingService.PatientProfile.cs` لتوحيد مرجع ساعة availability؛ اختبار `BookingClockTests.cs` وإعدادات ساعة fixtures في `BookingHttpTests.cs` و`PatientProfileRescheduleTests.cs`؛ `.gitignore` لعزل `.demo/`؛ وأداة `Tools/ClinicDemo/*`. في frontend أضيف `environment.demo.ts` وإعدادا build/serve باسم demo في `angular.json` وأداة `tools/verify-clinic-demo.cjs`. بقية الملفات الجديدة تقارير وCSV وmanifest وأدلة تنفيذ؛ لم تعدل المصادقة أو العقود أو التسعير أو CSS التطبيق.

الأوامر الكاملة والحسابات ومكان كلمة المرور المحلية وتعطيل التوصيل الخارجي في [DEMO_DATA.md](DEMO_DATA.md). المتصفح: من frontend شغل `node tools/verify-clinic-demo.cjs` أثناء تشغيل خادمي 7334 و4312؛ يستخدم Playwright الموجود في `../uat-artifacts/node_modules/playwright` أو مسار `PLAYWRIGHT_MODULE`، ولا يضيف اعتماداً إلى التطبيق. بعد إيقاف `serve` أعد seed/verify ثم `python Tools/ClinicDemo/export_evidence.py` لتصدير الأدلة. قفل `operation.lock` يمنع تشغيل seed/verify/serve معاً على نفس namespace؛ لا تحذف القفل لحل عملية ما زالت حية.

السجلات الخام المحلية: `.tools/business-audit/final/final.trx`، `.tools/business-demo-final-replay.log`، `.tools/business-demo-verify.log`، وfrontend `tmp/business-audit-frontend-baseline.log`, `business-audit-build.log`, `business-audit-demo-build.log`, `business-demo-browser.log`. لم يحدث commit أو push أو deployment.
