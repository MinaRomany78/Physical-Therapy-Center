# تحليل العمل الفعلي — مركز العلاج الطبيعي

تاريخ الفحص: 2026-12-22. تاريخ العيادة في العرض: 2026-12-22، الساعة 13:00، `Africa/Cairo`. هذا وصف للتنفيذ الحالي، وليس مواصفات متخيلة أو اعتماداً طبياً أو محاسبياً. لا توجد تغييرات في المزايا التجارية ضمن هذا العمل.

## قراءة النتائج والأدلة

- **منفذ ومتحقق**: تحقق آلي منفذ، أو قراءة HTTP فعلية، أو فحص بيانات محفوظة. نطاق كل دليل موجود في [مصفوفة السيناريوهات](BUSINESS_SCENARIOS.csv) و[نتائج التحقق](BUSINESS_VERIFICATION.md).
- **منفذ وغير متحقق**: المسار موجود في الشيفرة لكن لم ينفذ بالموفر/الخدمة المعنية.
- **جزئي**: يوجد جزء من العملية ولا توجد بقية الخطوات المطلوبة.
- **موثق وغير موجود**: ادعاء في الوثائق لا يطابق مساراً حالياً؛ لا تعني الوثيقة القديمة أن الميزة تعمل.
- **استنتاج يحتاج تأكيداً**: تفسير تجاري يتطلب قرار صاحب المنتج، ولا يسجل PASS.

فُحصت مسارات Angular في `../physical-therapy-project-Admin-Panel/src/app/app.routes.ts`، الحراس والخدمات والشاشات الفعلية للاستقبال والأخصائي والطبيب والإدارة، جميع Controllers، خدمات التطبيق، كيانات Domain وتهيئات EF والفهارس وملفات migrations، المصادقة، SignalR وعامل الإشعارات، الاختبارات والوثائق الجذرية. جرد endpoints وصلاحياتها مستخرج من API الفعلي في `DemoData/egyptian-clinic-v3-20261222-20261222/api-permissions.csv`؛ يشمل أيضاً المسارات القديمة، ولا يغني عن قيود ملكية المريض الديناميكية.

الوثائق `BOOKING_WORKFLOW.md` و`COURSE_FINANCE.md` و`OPEN_ASSESSMENT_CHECKOUT.md` و`DOCTOR_WORKSPACE.md` و`RECEPTION_ACCESS.md` مفيدة، لكن تواريخ الموافقات ونتائج الاختبارات القديمة لا تثبت حالة قاعدة حالية. `DATABASE_TARGET_AUDIT.md` فحص تاريخي: المشروع الآن يحتوي `UserSecretsId`، خلاف وصفه القديم. لم تُقرأ الأسرار ولم يُتصل بقاعدة SQL البعيدة.

## الأدوار والحدود

الأدوار الفعلية سبعة: `Receptionist`, `Senior`, `Doctor`, `Ceo`, `Admin`, `Owner`, `Patient`. المصدر: `PTCenter.Infrastructure/Identity/Seeds/DefaultRoles.cs`. اسم `SuperAdmin` في واجهة المستخدم ليس دوراً ثامناً مزروعاً في الخلفية. التفصيل في [مصفوفة الأدوار](BUSINESS_ROLE_MATRIX.md).

صلاحيات Controller على مستوى الفئة والطريقة تتقاطع، ولا يُستبدل أحدهما بالآخر. بعد ذلك توجد قيود الخدمة والملكية والجنس والتعيين. `DoctorClinicalScopeFilter` يحد الطبيب ذي الدور السريري المنفرد بالمريض/الموعد المعين له؛ الخدمات الحديثة تعيد التحقق من التعيين. حارس Angular ليس حد الأمان: يفحص الواجهة ويمنح `Admin` و`SuperAdmin` تجاوزاً عاماً، لكنه لا يمنح `Owner` التجاوز نفسه. لذلك قدرات Owner الخلفية أوسع من بعض مسارات واجهته. لا توجد بوابة مريض مكتملة رغم وجود حساب ودور Patient.

## 1. الهوية والتسجيل والبحث

**الفاعل/الشروط:** الاستقبال أو `Ceo/Admin/Owner` يسجل المريض من شاشة المرضى، ويدخل الاسم والجنس والميلاد والهاتف وطريقة التمويل. شركة التأمين، إن اختيرت، يجب أن تكون موجودة وفعالة. المسارات: `api/Patients`؛ راجع جرد API لأسماء إجراءات legacy. إنشاء المستخدمين الإداريين عبر `api/Users/*` مقيد بالإدارة.

**الأثر:** ينشأ `ApplicationUser` بدور Patient وسجل `Patient`، وقد تنشأ InsuranceDetails. الاسم العربي محفوظ Unicode. البريد اختياري في تسجيل الاستقبال، والتحقق من بريد مكرر موجود؛ الهاتف ليس مفتاح منع ازدواج وحيداً. يعاد المحفوظ عند نفس `RegistrationOperationKey` ونفس محتوى الطلب؛ اختلاف المحتوى أو حذف التسجيل ينتج 409. اسم المستخدم مولد وتفرد Identity مع إعادة محاولة محدودة. إنشاء المريض لا يرسل بريد ترحيب، و`EmailConfirmed=false`؛ كلمة المرور المولدة ليست بيانات دخول موظف.

**التعديل/الاسترداد:** تحديث بيانات المريض والتأمين له تحقق ومراجعة للتاريخ المحفوظ؛ لا يعني تعطيل شركة إعادة كتابة الاتفاقات القديمة. البحث يطابق الاسم والهاتف وبيانات الهوية المدعومة، مع pagination في الخادم. فشل حفظ التسجيل يعالج داخل transaction، ولا يعاد النقر بمفتاح جديد قبل فحص العملية الأصلية. الحذف soft delete في الكيانات التي تحمل مرشحه؛ لا تستخدمه لتنظيف بيانات العرض.

**المصادقة:** `api/Auth/Login` يتحقق من النشاط وتأكيد البريد وIdentity lockout. JWT يتحقق كذلك من الحساب الفعلي وأدواره الحالية في كل مصادقة؛ تغيير الأدوار يبطل الجلسة القديمة. التسجيل العام وGoogle ينشئان Patient فقط، لا دور موظف من الطلب. OTP للتسجيل واستعادة كلمة المرور موجود، ويستخدم SMTP؛ تم تعطيل النقل الخارجي في العرض ولم ينفذ Google/SMTP حقيقياً. لا يُسجل نجاح خارجي لهما.

**الأدلة:** `PatientService.cs:AddAsync/UpdateAsync/GetAllAsync`, `PatientConfiguration.cs`, `AuthService.cs`, `InfrastructureExtensions.cs:OnTokenValidated`, `AuthController.cs`, `PatientRegistrationHttpTests.cs`, `ReceptionAccessTests.cs`.

## 2. التقييم الأولي وتسليم الخطة

**الفاعل/التتابع:** الاستقبال يختار مريضاً بلا تقييم مكتمل، ثم Senior من نفس الجنس وغرفة فعالة وموعد 60 دقيقة. يستخدم `GET api/Bookings/patients/{id}`, clinicians، ثم `POST preview` و`POST api/Bookings`. التقييم الأولي موعد مفرد، وليس مجموعة جلسات علاج.

**المال:** المريض النقدي يختار Free أو Paid؛ Paid يحتاج سعراً صريحاً، والحجز وحده ليس سداداً. المؤمَّن يعفى من رسم التقييم وفق السياسة الحالية حتى إن كان الاعتماد Pending؛ هذا لا يمنح إذناً لجلسات علاج مؤمنة. تنشأ فاتورة Waived أو Pending/Paid ومدفوعات حقيقية فقط عند التحصيل.

**الوصول والتوقيع:** الاستقبال يسجل الوصول؛ Senior يحفظ draft أو يعتمد `POST api/Bookings/assessments/complete`. الاعتماد ينشئ Assessment مكتمل وTreatmentPlan وجلساته المرقمة ويعين طبيباً مؤهلاً من نفس الجنس. العدد 1–200 والتكرار الأسبوعي 1–7. شدة `Assessment.Status` ليست اكتمال التقييم؛ المعيار `CompletedAt`.

**الخروج مستقل:** يمكن خروج المريض بدنياً من التقييم قبل توقيع Senior. يبقى التقييم المفتوح حاجزاً أمام حجز جديد، وتظهر مهمة توقيع/متابعة في اليوم التالي أيضاً. `checkout-review` ليس قفلاً لتسجيل الخروج من النظام؛ يجمع عدم الحسم والحضور والخروج والتوقيع. فشل التحديث لا يبرر إعادة إنشاء التقييم. مهمة المتابعة قابلة لإعادة الإرسال بدون تضخيم الإشعارات.

**الأدلة:** `BookingService.cs:ContextAsync/CompleteAssessmentAsync/CompleteExistingAssessmentAsync`, `BookingService.Assessment.cs`, `BookingService.OpenAssessments.cs`, `BookingService.CheckoutReview.cs`، `OpenAssessmentBookingTests.cs`, `UnsignedAssessmentHttpTests.cs`, `AssessmentReminderHttpTests.cs`. أسماء ملفات الأدلة التفصيلية المثبتة لكل اختبار موجودة بالمصفوفة.

## 3. حجز العلاج والموارد

**الشروط:** تقييم موقع، خطة Active، طبيب مؤهل، جلسات قابلة للتخصيص، اتفاق مالي، غرفة فعالة، ساعات عمل محفوظة. المؤمَّن يحتاج اعتماد Approved وعدد جلسات متاحاً وcopay صالحاً. حجز العلاج من `receptionist/bookings` يمر بنفس preview ثم create، وكل عملية لها مفتاح ثابت وبصمة الطلب.

**القيود:** جلسات 60 دقيقة، طلب 1–200 موعد، لا أوقات مكررة أو تداخل لنفس المريض، تغطية فترة الموعد كاملة داخل ساعات الطبيب، لا غياب متداخل. لا تسمح نافذة يوم بموعد يعبر منتصف الليل. أسبوع الوصفة السبت–الجمعة بتوقيت القاهرة؛ الإلغاء وNoShow لا يعدان ضمن عدد الحجوزات الأسبوعية. الطبيب يسمح بحد أقصى موعدين متداخلين في غرفتين مختلفتين؛ Senior حصري. سعة الغرفة المحفوظة تحكم الفترة كاملة. الوصول وبدء العلاج يعيدان فحص الإشغال الحي، ولا يكفي نجاح preview سابق.

**الأثر:** BookingBatch + Appointments + تخصيص TreatmentPlanSession + اتفاق وفواتير/مدفوعات حسب النموذج. لا تعني حيازة قالب جلسة أن كل جلساته قد حجزت أو انتهت. الرقم المحجوز لا يتكرر في جلسة فعالة أخرى.

**التزامن:** Serializable transaction، فهارس فريدة، قفل التطبيق على SQL Server، وبصمات idempotency. نفس المفتاح ونفس القيم يعيد النتيجة؛ نية مختلفة بنفس المفتاح ترفض. فشل حجز متعدد يجب ألا يترك حفظاً جزئياً. اختبارات SQLite تثبت قيودها والمسارات؛ لا تثبت `sp_getapplock` أو تنافس SQL Server الفعلي.

**الاسترداد:** إعادة الجدولة متاحة لموعد Pending مستقبلي غير مبدوء؛ expected version يمنع تأكيد نسخة قديمة، مع audit قبل/بعد وإبقاء الفاتورة/التخصيص. الغياب: preview التأثير ثم حفظ فترة غياب؛ الاستقبال يتواصل ويختار بديلاً/وقتاً صالحاً، وقد يلزم consent موثق لاستثناء الجنس في مسار recovery. لا تتحول رسالة التواصل إلى SMS فعلي. لا توجد أجندة عطلات قومية تلقائية؛ إغلاق الجمعة في العرض ناتج عن ساعات العمل المزروعة.

**الأدلة:** `BookingService.cs:PreviewCoreAsync/CreateAsync`, `ClinicalCapacity.cs`, `BookingService.PatientProfile.cs`, `BookingService.Absence.cs`, `ClinicMutationLock.cs`, `ClinicianAbsenceRules.cs`, `BookingBatchConfiguration.cs`, `AppointmentScheduleChangeConfiguration.cs`, `AbsenceRecoveryHttpTests.cs`, `Pr6MergeIntegrationTests.cs`.

## 4. الحضور والعلاج والملاحظات والخروج

**التسليم بين الأدوار:** الاستقبال يسجل arrival في يوم الموعد بالقاهرة، وبعد تحقق تغطية المريض المالية. `Pending → InProgress` لا يعني أن الطبيب بدأ العلاج. الطبيب المعين يفتح `doctor/session-notes/:appointmentId` ويبدأ `POST api/Doctor/appointments/{id}/start`؛ ينشأ سجل TreatmentSessionRecord. يحفظ ملاحظات مع expected version، ثم ينهي العلاج عبر `/end`. الاستقبال يسجل الخروج البدني لاحقاً. القياسات الزمنية Planned، ActualCheckIn/Out، TreatmentStartedAt/EndedAt منفصلة.

**الأثر:** اعتماد نهاية العلاج يضبط SessionStatus.Completed ويحدث CompletedSessions ويؤرخ Invoice.DeliveredAt. خروج جلسة علاج قبل نهاية الطبيب يرفض. إعادة start/end أو طلب قديم لا تضاعف الإكمال أو تسحق الملاحظات؛ تعارض النسخة يعالج بإعادة التحميل، لا بزيادة version في العميل تخميناً.

**الإلغاء والغياب:** Cancel قبل الموعد ولمريض لم يصل، مع سبب ومفتاح عملية. NoShow فقط بعد نهاية الموعد المخططة ولغير الواصل. لا تستخدم status العام لتجاوز هذين المسارين. Cancel يحرر رقم الجلسة غير المستهلك؛ الحجز التالي يعيد ربط الفاتورة نفسها ولا ينشئ رسماً مكرراً. NoShow يحتفظ بالتخصيص ويحتاج مراجعة موظف؛ موعد تعويضي يحتاج رقماً آخر متاحاً. التاريخ والمال لا يمسحان بمجرد الغياب.

**الأدلة:** `BookingService.cs:TransitionAsync`, `BookingService.Attendance.cs:CloseUnattendedAsync`, `DoctorWorkspaceService.cs`, `CourseFinanceGate.cs`, `AttendancePolicyTests.cs`, `DoctorWorkspaceHttpTests.cs`.

## 5. إعادة التقييم ونهاية الكورس

**الفاعل/الخطوات:** الطبيب المعين ينشئ طلباً من جلسة مرتبطة بالخطة، بسبب SymptomsChanged/ProgressConcern/PlanReview/Other وملاحظات وتوصية Continue/Pause. طلب نشط واحد لكل خطة. Senior مؤهل يستلم الطلب `Requested → InReview`، ثم يكمل بقرار Continue/Revise/Discharge أو يلغي مع سبب. القيم والنسخ والتعيين تعاد مراجعتها في الخدمة.

**الأثر:** ينشأ سجل ReassessmentRequest وإشعارات. الإكمال يسجل Assessment وReAssessment؛ Revise ينشئ خطة جديدة وجلسات جديدة واتفاقها المالي مستقل عند الحجز. Continue يغلق المراجعة؛ Revise/Discharge يتركان ReviewRequired كي يراجع الموظف الحجوزات والتمويل. الخطة القديمة لا تختفي تلقائياً.

**حدود مهمة:** لا توجد مرحلة Scheduled أو موعد إعادة تقييم مستقل في هذا المسار. «requested but not scheduled» تعني انتظار المراجعة، وليست حجزاً ضائعاً. Discharge لا يلغي الحجوزات المستقبلية ولا يحول StatusPlan إلى Inactive تلقائياً. لا يوجد StatusPlan.Completed أو Expired؛ انتهاء الأعداد استنتاج من الأعداد والحالة، وليس انتقالاً تلقائياً إلى حالة كورس نهائية. الإلغاء/انتهاء الصلاحية التلقائي للكورس غير متاح كدورة عمل كاملة.

**الأدلة:** `ReassessmentService.cs`, `ReassessmentRequestsController.cs`, `TreatmentPlan.cs`, `Enums/Enums.cs:StatusPlan`, `DoctorWorkspaceTests.cs`, `DoctorWorkspaceHttpTests.cs`؛ سيناريوهات المراجعات الفعلية ونتائجها موصولة بالمصفوفة.

## 6. التسعير والتحصيل والحسابات

كل مبالغ الأعمال decimal بحد أقصى 999999999 ومنزلتين، والأسعار موجبة حيث يلزم. تقبل None/Fixed/Percent، والنسبة 0–100؛ لا تجمع حقول الخصم القديمة والجديدة. التقريب `MidpointRounding.AwayFromZero`. `Allocate` يوزع القروش الباقية على أرقام الجلسات الأولى، بحيث يساوي مجموع الفواتير الاتفاق بالضبط.

**الاتفاق:** اتفاق واحد لكل TreatmentPlan، يثبت نوع التمويل والشركة ونسبة المريض والسعر والوصفة والجلسات المغطاة؛ لا يعاد تفسير سجل قديم بتغيير تأمين المريض الحالي. Package ينشئ التزام وفواتير جميع الجلسات المغطاة؛ PerSession النقدي يظهر التزام الجلسات التي تجسدت فعلياً في فواتيرها. التأمين يجبر Package ولا يسمح بخصم تأمين في هذا المسار، وعدد التغطية يحده الاعتماد المتبقي عبر الاتفاقات.

**التحصيل:** Payments بحالة Paid هي المقبوض الحقيقي. booking أو invoice ليس قبضاً. يمكن كامل أو جزئي أو بدون دفع. Package يشترط تغطية الكلفة التراكمية للجلسات المستهلكة/الجلسة المراد بدؤها؛ PerSession يحتاج فاتورة الموعد نفسه، لذلك التحصيل المحدد للموعد يستخدم `CollectForAppointmentAsync` ولا يفترض أن تحصيل الحساب العام سيصل لهذه الفاتورة. لا يقبل زيادة على رصيد المريض؛ retry ثابت يمنع تكرار القبض. سجلات الأقساط وعود استحقاق وليست قبضاً.

`Invoice.PaidAmount` يمثل مقبوض المريض فقط؛ مدفوعات شركة التأمين منفصلة بـ PayerType، وحالة الفاتورة قد تستند إلى مجموع الطرفين. Remaining patient لا يساوي earned insurer ولا planned insurer. Cash/Visa/EWallet/BankTransfer/Online طرق تحصيل مسجلة، وليست تكاملاً ببوابة دفع. لا توجد دورة refund/credit-note مكتملة؛ لا تستخدم مبلغاً سالباً لاختلاق استرداد.

**التأمين:** الخدمات المسلمة ذات دليل تمويل صالح تصبح مؤهلة للمطالبة. تختار الإدارة الشركة وشهر الخدمة والفواتير ثم SubmitMonthly. مطالبة فريدة لكل فاتورة، batch بمرجع ومفتاح ثابت. الشيك ReceivedOn، البنك، الرقم والمبلغ والـ allocation preview/hash؛ تعديل الرصيد قبل التأكيد يرفض snapshot القديم. يوزع القبض على مطالبات فعلية ولا يعاد قبضها فوق المتبقي. شهر الخدمة يختلف عن يوم القبض. receipt history يعرض كامل الإيصال وما خصص للنطاق، فلا يجوز جمع كامل الشيك مرة لكل شهر. Legacy recovery مسار مراجعة مقيد ولا يصنع دليلاً على خدمة غير مسلمة.

**الأدلة:** `CourseFinanceService.cs`, `CourseFinanceGate.cs`, `CourseFinanceInsurance.cs`, `InsuranceFinanceService.cs`, `CeoReadService.cs:Ledger/Scope`, `CourseFinance*Tests.cs`, `FinancialApiAuditTests.cs`, `InsuranceMonthHttpTests.cs`, `CeoTablePaginationTests.cs`.

## 7. الإشعارات والمراجعة والتقارير

`InboxWriter` ينشئ InboxNotification محفوظاً بمستلم ومصدر deduplicated. قائمة `api/notifications` والشارة والـ target وread/read-all مرتبطة بالمستخدم؛ قراءة الجميع snapshot لا تمحو إشعارات وصلت بعده. رابط الإشعار يعيد التحقق من صلاحية الهدف. SignalR `/api/realtime` ينشر تغييرات بعد commit، والتراجع لا يعلن نجاحاً. العامل `InboxDeliveryWorker` يجرب التوصيل المحلي مع تأخير وbackoff وحد محاولات؛ لا يمثل خدمة SMS. تم إيقاف العامل في العرض لحفظ التكرارية، ولذلك وصول SignalR الحي ليس من تحقق العرض المتصفح عبر proxy.

Reception dashboard يفصل اليوم والإجمالي والتحصيل الحقيقي وpending payments. جدول اليوم يدعم filters وpagination؛ Needs attention وDaily checkout review نوافذ تشغيلية، وتشمل المراجعة الزيارات الأقدم غير المحسومة. Senior يعرض تقييمات/مراجعات، والطبيب جدوله المعين. CEO overview يفصل receipts خلال الفترة، balances الحالية، الخدمات والغياب والإشغال؛ لا تجمع الأرقام المختلفة كمقياس دخل واحد.

التقارير الخلفية: patient-collections، insurer-collections، patient-outstanding، insurer-receivables، activity، workload. pagination والتصدير يحافظان على filters وtotals الكاملة، وليس تجميع صفحة ظاهرة. activity/workload يستخدمان SQL Server `DateDiffSecond`؛ محدودية SQLite موثقة في نتائج التنفيذ، ولا تعني إثبات عطل SQL Server. لا يُرسل ملف عرض إلى تطبيق بعيد كي يبدو هذا المسار ناجحاً.

**الأدلة:** `Program.cs`, `PTCenter.Api/Realtime/*`, `InboxWriter.cs`, `NotificationsController.cs`, `NotificationTargets.cs`, `ReceptionistsController.cs`, `CeoReadService.cs`, `CeoWorkspaceController.cs`, `NotificationInboxHttpTests.cs`, اختبارات realtime والتقارير الموجودة بالمصفوفة.

## 8. الإعدادات والموظفون والغرف والمستندات

| المسار التشغيلي | الفاعل والخطوات والقيود | الأثر والحالة | الفشل والاسترداد والأدلة |
|---|---|---|---|
| الموظفون والساعات | الإدارة من `ceo/staff`، `POST api/Users/Add/Update`، و`PUT api/ceo/staff/{id}/status`. اسم وهوية وأدوار موجودة وميلاد غير مستقبلي؛ حتى 28 نافذة أسبوعية، day 0–6، البداية قبل النهاية، لا تداخل في اليوم. `WorkingHours=null` يحفظ السابق؛ القائمة الفارغة تزيل النوافذ | ApplicationUser وUserRoles وDoctorSchedules؛ IsActive مستقل عن حذف الهوية. الحذف legacy يرفض ويوجه إلى التعطيل. تغيير الأدوار يجعل JWT القديم غير صالح | version/ConcurrencyStamp قديم ينتج 409، وتعطيل الذات ممنوع، والعمل المستقبلي/العلاج الجاري يمنع تغييراً يبطل حجزاً. عالج التغطية أو الجدولة ثم أعد قراءة النسخة. `UserService.cs`, `CeoManagementService.cs`, `StaffSafety`, `StaffWorkingHoursHttpTests.cs` |
| الغرف والصيانة | الاستقبال/الإدارة من `receptionist/rooms`؛ `GET/POST/PUT api/Rooms` و`PATCH {id}/maintenance`. الاسم مطلوب والسعة عدد موجب؛ availability يختبر 1–200 فترة من 60 دقيقة | Room وIsActive؛ Available/Occupied مشتقان من الوصول والخروج، وMaintenance ناتجة عن عدم النشاط. التقييم والجلسة المنتظرة للخروج يحتلان الغرفة، ولا يحول انتهاء الوقت المخطط الغرفة إلى فارغة | خفض السعة دون الحجوزات/الإشغال، تعطيل/صيانة مع عمل قائم أو مستقبلي، وحذف غرفة لها أي تاريخ مواعيد ترفض. أعد جدولة العمل ثم عدل الإعدادات؛ لا تمسح التاريخ. `RoomService.cs`, `RoomsController.cs`, `ClinicalCapacity.cs` |
| شركات التأمين | الإدارة من `ceo/insurance/companies`؛ create/update/search عبر `api/InsuranceCompanies`. اسم غير فارغ وغير مكرر دون اعتبار حالة الأحرف، بيانات الاتصال والبوابة اختيارية ضمن العقد | شركة فعالة/غير فعالة، مع linked patients؛ تعطيلها يمنع اختياراً جديداً لكنه لا يعيد تسعير اتفاق قديم. Delete لشركة غير مستخدمة يعطلها ويحفظ تاريخها | version قديم يرفض 409؛ وجود مرضى أو اتفاقات أو مطالبات أو شيكات يمنع الحذف ويوجه للتعطيل. أعد القراءة قبل إعادة المحاولة. `InsuranceCompanyService.cs`, `InsuranceCompaniesController.cs` |
| مستندات التأمين | الاستقبال/الإدارة يرفع multipart عبر `POST api/InsuranceDocuments/Add` لمريض محفوظ؛ الطاقم يقرأ وفق النطاق، والطبيب معين للمريض. `GET {id}/file` محمي بالمصادقة | InsuranceDocument وملف محلي محفوظ باسم/مسار محكوم؛ PDF أو JPEG أو PNG، محتوى مطابق للامتداد، حجم موجب وحتى 10 MiB لكل ملف. operation key وبصمة الملفات للاسترداد دون نسخ | دفعة غير صالحة ترفض؛ ملفات مختلفة بنفس المفتاح أو نسخة محذوفة تنتج 409. فشل I/O/DB يرد المعاملة ويحاول إزالة ملفات الدفعة نفسها. لا تضع الملف على URL عام ولا تفترض أن امتداد pdf وحده يكفي. `InsuranceDocumentService.cs`, `InsuranceDocumentsController.cs`, `DocumentUploadPolicyTests.cs` |
| هوية العيادة والتقارير | الإدارة تعدل `api/ceo/settings` وتقرأ overview/reports/export، والمستخدم المصادق يقرأ `api/clinic-identity` للعنوان العام | ClinicSettings version وتغييرات metadata؛ لا يغير ذلك سعر اتفاق محفوظ. القوائم paginate/filter في الخادم وفق العقد؛ patient list في واجهة الاستقبال قد تجمع صفحات الدليل قبل العرض المحلي | request/version/filter غير مدعوم يرفض بدلاً من تجاهله أو اختلاق مجموع. قارن totals بكامل النطاق لا الصفحة الظاهرة. `CeoReadService.cs`, `CeoManagementService.cs`, `CeoWorkspaceController.cs`, `CeoTablePaginationTests.cs` |

هذه إعدادات فعلية، وليست سجلات علاجية. وجود جزء من إعداد قديم في API لا يعني أن كل دور يرى زر تعديله في Angular؛ صلاحيات كل endpoint وقيوده في الجرد. لم تزرع ملفات مرفوعة أو تغييرات عيادة غير لازمة كي تزيد الأعداد.

## الزمن والتخزين والمخطط

الأوقات المدخلة ذات offset تتحول UTC، و`UtcDateTimeConverter` يمنع تفسير UTC كتوقيت متصفح. نطاق يوم القاهرة نصف مفتوح [Start,End)، ويختلف طوله في DST. `ClinicCalendar` يعالج منتصف ليل غير صالح والوقت الملتبس؛ الاختبارات تشمل حدود القاهرة وDST. سياسة حجز موعد عابر لمنتصف الليل مقيدة بساعات اليوم نفسها، ولا تعني أن القاعدة لا تستطيع تخزين سجل تاريخي قرب الحد.

`ApplicationDbContext` يضيف created/updated actor/time، ويرشح soft-deleted rows حيث التهيئة محددة. توجد مفاتيح أجنبية وفهارس فريدة لتسجيل المريض والعملية والاتفاق والجلسة والفاتورة والمطالبة ونسخة طلب المراجعة النشط. يوجد تاريخ migrations محفوظ؛ عرض SQLite يستعمل النموذج الحالي بـ EnsureCreated على ملفه الخاص فقط، ولا يطبق/يعيد كتابة SQL Server migrations ولا يشهد على انحراف مخطط أي قاعدة بعيدة.

أصلح هذا العمل مرجع الساعة في `WorkingTimeConflicts` ليستخدم `CurrentInstant` الموجود بدلاً من ساعة الجهاز. لم تتغير قاعدة منع الحجز الماضي. بقية مسارات legacy تستعمل UtcNow مباشرة عند ختم السجلات؛ العرض يعالج الختم التاريخي بمحول **خاص بأداة العرض** موضح في [تعليمات البيانات](DEMO_DATA.md)، وهذه ليست دعوى أن الإنتاج يدعم محاكاة الزمن كاملة.

## الفجوات وقرارات العمل المطلوبة

| البند | التصنيف | الأثر/التصرف |
|---|---|---|
| بوابة Patient ودخول المريض المسجل عبر الاستقبال | جزئي | الدور/الحساب موجودان؛ لا تدفق واجهة مريض مكتمل، ولا بيانات دخول معلومة للمريض تلقائياً |
| حجز مستقل لإعادة التقييم وحالة Scheduled | غير مدعوم | استخدم queue المراجعة؛ لا تخترع موعداً |
| Expired/Completed كورس تلقائي، إلغاء تلقائي بعد Discharge | جزئي/غير مدعوم | يحتاج سياسة معتمدة قبل أي تطوير؛ لا تحذف حجوزات ضمن seed |
| refund وإشعارات SMS وبوابة دفع وعطلات وطنية | غير مدعوم في التنفيذ المفحوص | ليست سيناريوهات PASS |
| Owner مقابل حارس Angular، وSuperAdmin مقابل أدوار الخلفية | عدم اتساق منفذ، فحص كود | يحتاج قرار توحيد الأدوار؛ تبقى حماية الخلفية المرجع |
| الساعات الفارغة | عدم اتساق منفذ، فحص كود | availability يرفض WorkingHoursNotConfigured، بينما StaffSafety يعتبر غياب النوافذ unrestricted؛ لا تُزرع ساعات فارغة للطبيب |
| أختام الزمن legacy | منفذ وغير موحد | محول seed محلي، وباقي إصلاح الإنتاج خارج النطاق |
| SQL Server concurrency/migrations وactivity/workload | منفذ وغير متحقق محلياً على SQL Server | اختبارات SQLite/توليد SQL لا تكفي؛ يلزم SQL Server اختبار معزول مصرح به |
| SMTP/Google والتسليم الحي عبر proxy | غير متحقق خارجياً | لم ترسل رسائل ولا معاملات؛ tests محلية لا تعتمد مزوداً خارجياً |

تفاصيل الحالات المؤكدة فعلياً وأكواد HTTP والعدد الحقيقي للبيانات والاختبارات في [BUSINESS_VERIFICATION.md](BUSINESS_VERIFICATION.md). لم ينفذ هذا العمل تغييرات تسعير أو صلاحيات أو ميزات تجارية لمعالجة الفجوات.
