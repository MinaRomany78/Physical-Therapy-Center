# مخططات دورة العمل الفعلية

تقرأ مع [التحليل](BUSINESS_ANALYSIS_AR.md). العقد التي تمثل قرار موظف لا تعني أتمتة غير موجودة.

## رحلة المريض وتسليم المسؤولية

```mermaid
flowchart TD
    R[Receptionist: تسجيل المريض] --> P[Patient + ApplicationUser/Patient role]
    P --> B[حجز تقييم مفرد: preview ثم create]
    B --> F{Free / Paid / Insurance waiver}
    F --> A[Receptionist: arrival بعد تحقق المال]
    A --> S[Senior: draft ثم توقيع التقييم]
    A --> O[Receptionist: خروج بدني مستقل]
    O --> U{هل التقييم موقع؟}
    U -->|لا| Q[مهمة توقيع + حاجز حجز جديد]
    Q --> S
    S --> T[خطة Active + جلسات مرقمة + طبيب معين]
    T --> G[اتفاق Package أو PerSession + حجوزات وفواتير]
    G --> C[تحصيل المريض وفق payment gate]
    C --> I[Receptionist: وصول الجلسة]
    I --> D[الطبيب المعين: start ثم notes/version]
    D --> E[الطبيب: end؛ إكمال جلسة ودليل تسليم]
    E --> X[Receptionist: checkout]
    E --> RE[طلب إعادة تقييم إن لزم]
    E --> INS[مطالبات مؤمَّن عن الخدمات المسلمة]
    INS --> REC[تحصيل شركة وتخصيص على المطالبات]
    X --> BAL[استعراض الرصيد والجلسات المتبقية]
```

## الموعد ليس الحالة السريرية نفسها

```mermaid
stateDiagram-v2
    [*] --> Pending: حجز ناجح
    Pending --> InProgress: وصول في يوم العيادة + تغطية مالية
    Pending --> Cancelled: قبل الموعد، لم يصل، سبب ومفتاح
    Pending --> NoShow: بعد النهاية المخططة، لم يصل، سبب ومفتاح
    InProgress --> Completed: خروج بدني؛ جلسة العلاج تتطلب end سريري
    Cancelled --> [*]: الرقم متاح لإعادة الحجز، التاريخ باق
    NoShow --> [*]: التخصيص محتفظ به، مراجعة موظف
    Completed --> [*]
```

```mermaid
stateDiagram-v2
    [*] --> NotStarted
    NotStarted --> Treating: طبيب معين يبدأ بعد arrival
    Treating --> Treating: حفظ ملاحظات بنسخة صحيحة
    Treating --> Finalized: end + ملاحظات نهائية
    Finalized --> [*]: CompletedSessions وInvoice.DeliveredAt
```

التقييم قد يصبح الموعد الخاص به Completed بالخروج البدني مع بقاء Assessment.CompletedAt فارغاً. فلا تستخدم حالة الموعد كدليل توقيع.

## إعادة التقييم

```mermaid
stateDiagram-v2
    [*] --> Requested: طبيب معين + سبب + عملية ثابتة
    Requested --> InReview: Senior مؤهل يستلم بنسخة حالية
    Requested --> Cancelled: صاحب صلاحية + سبب
    InReview --> Cancelled: صاحب صلاحية + سبب
    InReview --> Completed: Senior يكمل
    Completed --> [*]
    Cancelled --> [*]
```

```mermaid
flowchart LR
    C[Completed] --> K{Decision}
    K -->|Continue| N[غلق المراجعة]
    K -->|Revise| P[خطة جديدة وجلسات؛ القديمة باقية]
    K -->|Discharge| R[ReviewRequired للموظف]
    P --> R
    R --> M[مراجعة فعلية للجدول والتمويل؛ لا إلغاء تلقائي]
```

لا توجد حالة Scheduled أو زيارة مستقلة تنشأ لهذا الطلب تلقائياً. StatusPlan له Active/Inactive فقط؛ استنفاد عدد الجلسات لا يولد حالة Completed جديدة.

## التأمين والتحصيل

```mermaid
flowchart TD
    AP[اعتماد المريض وشركة محفوظان] --> AG[اتفاق ثابت copay وتغطية]
    AG --> INV[فواتير نصيب مريض + نصيب شركة]
    INV --> PP[تحصيل مريض: gate]
    INV --> DEL[نهاية علاج + DeliveredAt]
    DEL --> EL{دليل خدمة وتمويل صالح؟}
    EL -->|نعم| SUB[مطالبة شهر خدمة + batch ومرجع]
    SUB --> PRE[Preview تخصيص الشيك + hash]
    PRE --> CH[تأكيد قبضة شركة بتاريخ ReceivedOn]
    CH --> AL[Payments على المطالبات الفعلية]
    AL --> PART{متبق؟}
    PART -->|نعم| DUE[رصيد شركة باق]
    PART -->|لا| PAID[تسوية المطالبة]
    PP --> PAT[PaidAmount المريض فقط]
```

المال المخطط والخدمة المكتسبة والمطالبة المقدمة والقبض الفعلي أربعة مقاييس مختلفة. الخلل أو الغياب لا يصنع استرداداً مالياً تلقائياً.
