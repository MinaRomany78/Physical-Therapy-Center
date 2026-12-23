"""Export executed evidence, without credentials or copied production configuration.
Run from the backend root after the documented test/seed commands (Python stdlib only).
"""
import csv
import hashlib
import json
import re
import sqlite3
import xml.etree.ElementTree as ET
from collections import Counter
from decimal import Decimal
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DATASET = "egyptian-clinic-v3-20261222-20261222"
OUT = ROOT / "DemoData" / DATASET
NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def profile(name):
    """Describe test fixtures, never imply a remote provider or live external service."""
    profiles = [
        ("Notification", "الإشعارات", "Staff (owned inbox)", "InboxNotifications, notification targets"),
        ("Realtime", "التحديث الفوري", "Staff", "committed clinic changes, connection scope"),
        ("Insurance", "التأمين", "Ceo/Admin/Owner", "InsuranceClaims, Payments, InsuranceChequeReceipts, Invoices"),
        ("Financial", "المال", "Receptionist/Ceo", "Invoices, Payments, TreatmentCourseAgreements"),
        ("Finance", "المال", "Receptionist/Ceo", "Invoices, Payments, TreatmentCourseAgreements"),
        ("Billing", "الحسابات", "Receptionist/Ceo", "Invoices, Payments, patients/accounts"),
        ("Absence", "الغياب والتغطية", "Receptionist/Ceo", "DoctorAbsences, Appointments, AppointmentScheduleChanges"),
        ("Recovery", "الاسترداد التشغيلي", "Receptionist/Ceo", "Appointments, AppointmentScheduleChanges"),
        ("Assessment", "التقييم", "Receptionist + Senior", "Assessments, TreatmentPlans, Appointments, InboxNotifications"),
        ("Attendance", "الحضور والخروج", "Receptionist + Doctor/Senior", "Appointments, TreatmentPlanSessions, schedule audit"),
        ("Doctor", "مساحة الطبيب والمراجعات", "Doctor + Senior + supervisory roles", "TreatmentSessionRecords, ReassessmentRequests, Appointments"),
        ("Ceo", "الإدارة والتقارير", "Ceo/Admin/Owner", "ledger projection, staff, report pages"),
        ("Staff", "الموظفون والساعات", "Ceo/Admin/Owner", "AspNetUsers, AspNetUserRoles, DoctorSchedules"),
        ("Registration", "تسجيل المريض", "Receptionist/Ceo", "Patients, AspNetUsers, registration operation"),
        ("Document", "المستندات", "Receptionist + assigned clinical staff", "InsuranceDocuments, protected local files"),
        ("Calendar", "الزمن", "Receptionist + Doctor/Senior", "Appointments, clinic-day query bounds"),
        ("Migration", "المخطط", "Developer/test fixture", "EF model and generated SQL; no live SQL Server write"),
        ("Identity", "المصادقة", "Anonymous/Staff", "AspNetUsers, JWT current identity checks"),
        ("Access", "الصلاحيات", "All roles/anonymous per fixture", "HTTP authorization and scoped patient records"),
        ("Profile", "ملف المريض والجدولة", "Receptionist + assigned Doctor", "Appointments, course profile, schedule audit"),
    ]
    for needle, *values in profiles:
        if needle.lower() in name.lower():
            return values
    return ["الحجز والتكامل", "Receptionist + clinical roles per fixture", "Appointments, sessions, agreements, related records"]


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    manifest = json.loads((OUT / "manifest.json").read_text(encoding="utf-8"))
    # Application services notify every eligible employee, including the model's baseline Admin.
    # Those events belong to the demo even though that recipient identity is not seed-owned.
    database = ROOT / ".demo" / DATASET / "clinic-demo.db"
    with sqlite3.connect(database.as_uri() + "?mode=ro", uri=True) as db:
        db.row_factory = sqlite3.Row
        inbox_ids = manifest["records"]["InboxNotifications"]
        placeholders = ",".join("?" for _ in inbox_ids)
        source_keys = [r[0] for r in db.execute(f"SELECT DISTINCT SourceKey FROM InboxNotifications WHERE Id IN ({placeholders})", inbox_ids)]
        placeholders = ",".join("?" for _ in source_keys)
        extra_inbox = [dict(r) for r in db.execute(f"SELECT * FROM InboxNotifications WHERE SourceKey IN ({placeholders}) ORDER BY Id", source_keys) if str(r["Id"]) not in set(inbox_ids)]
        user_ids = manifest["records"]["AspNetUsers"]
        placeholders = ",".join("?" for _ in user_ids)
        memberships = [dict(r) for r in db.execute(f"SELECT UserId,RoleId FROM AspNetUserRoles WHERE UserId IN ({placeholders}) ORDER BY UserId,RoleId", user_ids)]
    additional = {
        "provenance": "Notifications sharing the source keys of seed-owned events but addressed to baseline recipients; and composite Identity memberships of seed-created users. No baseline identity is modified.",
        "InboxNotifications": extra_inbox,
        "AspNetUserRoles": memberships,
    }
    companion = OUT / "supplementary-manifest.json"
    previous = json.loads(companion.read_text(encoding="utf-8")) if companion.exists() else None
    if previous is not None and previous != additional:
        raise ValueError("Supplementary records changed since the prior snapshot; evidence was not overwritten.")
    assert len(inbox_ids) + len(extra_inbox) == manifest["createdCounts"]["InboxNotifications"]
    assert len(memberships) == manifest["createdCounts"]["AspNetUserRoles"]
    companion.write_text(json.dumps(additional, ensure_ascii=False, indent=2), encoding="utf-8")
    trx = ROOT / ".tools/business-audit/final/final.trx"
    tree = ET.parse(trx)
    methods = {}
    for test in tree.findall(".//t:UnitTest", NS):
        method = test.find("t:TestMethod", NS)
        if method is not None:
            methods[test.attrib["id"]] = method.attrib
    results = sorted(tree.findall(".//t:UnitTestResult", NS), key=lambda x: x.attrib["testName"])
    rows, executed = [], []
    rows.append(dict(scenario_id="SEED-SUPPLEMENTARY-RECORDS", module="تتبع السجلات", role="Local read-only audit",
        prerequisites="أحداث seed محفوظة، ومصدر إشعار مشترك مع مستلم baseline؛ export سابق للمقارنة",
        steps="اقرأ كل إشعار لنفس source keys وعضويات المستخدمين؛ قارن snapshot السابقة والأعداد الحقيقية",
        expected_result="1242 إشعاراً لمستخدمي العرض + 18 لمستلم baseline = 1260؛ 136 عضوية؛ snapshot لم تتغير",
        affected_records="InboxNotifications, AspNetUserRoles (composite keys)", priority="P0", implementation_status="IMPLEMENTED",
        verification_status="PASS" if previous is not None else "EXECUTED_SETUP_NOT_INDEPENDENTLY_ASSERTED",
        evidence=f"DemoData/{DATASET}/supplementary-manifest.json; Tools/ClinicDemo/export_evidence.py",
        seed_record_refs="supplementary-manifest.json"))
    sources = list((ROOT / "PTCenter.Tests").glob("*.cs"))
    for result in results:
        name = result.attrib["testName"]
        definition = methods[result.attrib["testId"]]
        method = definition["name"]
        candidates = []
        for source in sources:
            text = source.read_text(encoding="utf-8-sig")
            match = re.search(r"\b" + re.escape(method) + r"\s*\(", text)
            if match:
                candidates.append((source, text[:match.start()].count("\n") + 1))
        source = "; ".join(f"{p.relative_to(ROOT).as_posix()}:{line}" for p, line in candidates)
        module, role, records = profile(name)
        status = {"Passed": "PASS", "Failed": "FAIL", "NotExecuted": "NOT_EXECUTED"}.get(result.attrib["outcome"], result.attrib["outcome"])
        sid = "TST-" + hashlib.sha256(name.encode()).hexdigest()[:12].upper()
        expected = re.sub(r"(?<=[a-z])_(?=[a-zA-Z])", " ", name.split(".")[-1])
        expected = expected.replace("_", " ")
        rows.append(dict(scenario_id=sid, module=module, role=role,
            prerequisites="قاعدة fixture معزولة؛ Arrange الخاص بالاختبار ومعاملاته؛ لا قاعدة العرض ولا اتصال بعيد",
            steps=f"نفذ الاختبار {name}؛ تسلسل الطلبات والتحققات في {source}",
            expected_result=expected, affected_records=records, priority="P1" if "Migration" in name else "P0",
            implementation_status="IMPLEMENTED", verification_status=status,
            evidence=source + "; final.trx; " + name,
            seed_record_refs="N/A: isolated test fixture IDs; intentionally not mapped to demo rows"))
        executed.append(dict(id=sid, test=name, result=status, duration=result.attrib.get("duration"), source=source))
    seed_titles = {
        "PAT-001": ("تسجيل المرضى", "Receptionist", "أنشئ المرضى بخدمة التسجيل والمفاتيح الثابتة", "120 مريضاً محفوظاً قبل مواعيده", "PAT-VOLUME"),
        "PAT-NEW": ("مريض جديد", "Receptionist", "افحص المرضى 1–10 في manifest والقاعدة", "لا حجوزات قبل التقييم", "PAT-NEW-NO-BOOKINGS"),
        "ASM-BOOK": ("حجز التقييم", "Receptionist", "preview ثم create للتقييم المفرد", "موعد وفاتورة مدفوعة أو إعفاء صحيح", "FIN-SPLIT"),
        "ASM-OPEN": ("تقييم غير موقع", "Senior + Receptionist", "افحص مهام التقييم والسياق المفتوح", "التوقيع مطلوب حتى بعد الخروج البدني", "ASM-TASKS"),
        "BOOK-BULK": ("حجز الكورس", "Receptionist", "احجز الأوقات المتاحة من خدمة الحجز", "حفظ متعدد متسق بدون صراع موارد", "BOOK-ROOM-CAPACITY"),
        "FIN-FULL": ("دفع كامل", "Receptionist", "حصّل الرصيد عبر خدمة الحساب", "مقبوض المريض محفوظ ومطابق للفواتير", "FIN-PATIENT-RECEIPTS"),
        "FIN-PARTIAL": ("دفع تدريجي", "Receptionist", "حصّل الحد المطلوب قبل وصول كل جلسة", "بعض الحسابات لها رصيد مع قبض سابق", "DASH-BALANCES"),
        "FIN-UNPAID": ("كورس مستقبلي غير مدفوع", "Receptionist", "احجز بدون دفع ثم اقرأ الرصيد", "لا قبض مصطنع ولا جلسة مستقبلية مكتملة", "DATES-NO-FUTURE-COMPLETE"),
        "ATT-CANCEL": ("إلغاء", "Receptionist", "ألْغِ قبل الموعد بسبب ومفتاح", "Cancelled وتاريخ محفوظ", "DATA-STATUSES"),
        "ATT-NOSHOW": ("عدم حضور", "Receptionist", "سجل بعد نهاية المخطط بسبب ومفتاح", "NoShow بدون حذف التخصيص", "DATA-STATUSES"),
        "ATT-CANCEL-REBOOK": ("إلغاء ثم إعادة حجز", "Receptionist", "احجز للمريض 56 بعد الإلغاء", "فاتورة جلسة فريدة لا تضاعف الرسم", "FIN-UNIQUE-SESSION"),
        "ATT-NOSHOW-REBOOK": ("تعويض NoShow", "Receptionist", "احجز رقماً آخر متاحاً للمريض 63", "التخصيص القديم باق والجديد صالح", "BOOK-WEEKLY"),
        "ATT-ARRIVED": ("وصل ولم يبدأ", "Receptionist + Doctor", "افحص المريض 51 في يوم المرساة", "ActualCheckIn موجود وTreatmentStartedAt فارغ", "STORY-ARRIVED"),
        "CLIN-ACTIVE": ("علاج جار", "Doctor", "افحص المريض 50 في يوم المرساة", "start محفوظ ولم ينه الطبيب العلاج", "STORY-TREATING"),
        "ATT-AWAITING-CHECKOUT": ("انتهى العلاج وينتظر الخروج", "Doctor + Receptionist", "افحص المريض 52 في يوم المرساة", "TreatmentEndedAt موجود وActualCheckOut فارغ", "STORY-AWAITINGCHECKOUT"),
        "CLIN-COMPLETE": ("إكمال الجلسة", "Doctor + Receptionist", "start ثم notes/end ثم checkout", "عداد الخطة يطابق الجلسات النهائية", "PLAN-COMPLETED"),
        "REA-REQUESTED": ("طلب مراجعة", "Doctor", "اطلب مراجعة من جلسة معينة", "Requested في queue", "DASH-REASSESSMENTS"),
        "REA-INREVIEW": ("استلام المراجعة", "Senior", "استلم بنسخة حالية", "InReview ومراجع محدد", "DASH-REASSESSMENTS"),
        "REA-COMPLETE": ("إنهاء المراجعة", "Senior", "سجل القرار والتقدم ثم أكمل", "Completed وAssessment موثق", "DASH-REASSESSMENTS"),
        "REA-CANCELLED": ("إلغاء المراجعة", "Senior", "ألغِ بسبب واضح", "Cancelled وتاريخ القرار باق", None),
        "PLAN-MULTIPLE": ("خطتان لمريض", "Senior + Receptionist", "Revise ثم حجز خطة جديدة", "خطة جديدة مستقلة دون إعادة كتابة الأولى", "FIN-UNIQUE-SESSION"),
        "INS-SUBMIT": ("مطالبة شهرية", "Ceo", "حدد الخدمات المسلمة ثم SubmitMonthly", "مطالبة محفوظة وفريدة لكل فاتورة", "INS-ACCOUNTS-HTTP"),
        "INS-CHEQUE": ("قبضة شركة", "Ceo", "preview hash ثم تأكيد الشيك وتخصيصه", "قبض فعلي على المطالبات لا يتجاوز الفاتورة", "FIN-TOTAL-RECEIPTS"),
        "ASM-SIGN": ("توقيع التقييم", "Senior", "وقع التقييم بعد الوصول ثم أنشئ الخطة", "اعتماد محفوظ وخطة قابلة للحجز", "PLAN-COMPLETED"),
        "PLAN-001": ("تخصيص جلسات الخطة", "Senior + Receptionist", "أنشئ الخطة ثم قارن عدادها بالجلسات", "العداد لا يتجاوز الوصفة ويطابق الإكمال", "PLAN-COMPLETED"),
    }
    checkmap = {c["id"]: c for c in manifest["verification"]}
    for sid, refs in sorted(manifest["scenarios"].items()):
        title, role, steps, expected, check = seed_titles.get(sid, (sid, "Seed actor", "راجع السيناريو في DemoSeeder", "صفوف فعلية محفوظة", None))
        # Existence alone is not PASS for a behavioral assertion.
        status = checkmap[check]["status"] if check in checkmap else "EXECUTED_SETUP_NOT_INDEPENDENTLY_ASSERTED"
        rows.append(dict(scenario_id=sid, module=title, role=role,
            prerequisites=f"dataset {DATASET}; seed={manifest['seed']}; anchor={manifest['anchor']}",
            steps=steps, expected_result=expected, affected_records=", ".join(sorted({r.split(':')[0] for r in refs})),
            priority="P0", implementation_status="IMPLEMENTED", verification_status=status,
            evidence=f"Tools/ClinicDemo/DemoSeeder.cs; manifest.json; associated check={check or 'none'}",
            seed_record_refs=";".join(refs)))
    for check in manifest["verification"]:
        rows.append(dict(scenario_id=check["id"], module="تحقق بيانات/API العرض", role="Actual role in HTTP evidence / local verifier",
            prerequisites=f"ملف العرض {DATASET}؛ JWT من Login حقيقي لقراءات HTTP",
            steps="نفذ seed ثم verify؛ الفحص المحدد في DemoVerifier.cs", expected_result=check["detail"],
            affected_records="manifest.records; endpoint-specific rows", priority="P0",
            implementation_status="IMPLEMENTED" if check["status"] != "LIMITATION" else "IMPLEMENTED_PROVIDER_LIMITATION",
            verification_status=check["status"], evidence="manifest.json#/verification; Tools/ClinicDemo/DemoVerifier.cs",
            seed_record_refs="manifest.json#/records"))
    gaps = [
        ("GAP-REA-SCHEDULED", "إعادة التقييم", "Senior", "تحويل Requested إلى Scheduled بموعد مستقل", "UNSUPPORTED", "لا توجد حالة Scheduled ولا عملية حجز مستقلة بهذا المسار؛ المراجعة queue"),
        ("GAP-PLAN-EXPIRY", "الكورسات", "Senior/Ceo", "انتهاء صلاحية تلقائي للكورس", "UNSUPPORTED", "StatusPlan Active/Inactive فقط؛ لا آلة حالات Expired"),
        ("GAP-REFUND", "المال", "Ceo/Receptionist", "استرداد مالي/credit note", "UNSUPPORTED", "لا مسار استرداد مكتمل؛ لا تختلق Payment سالباً"),
        ("GAP-PATIENT-PORTAL", "المريض", "Patient", "دخول ومتابعة المريض من بوابة", "PARTIAL", "دور وخلفية تسجيل موجودان؛ لا مساحة Angular للمريض"),
        ("GAP-HOLIDAYS", "الجدولة", "Ceo", "منع عطلة قومية تلقائي", "UNSUPPORTED", "الساعات والغياب موجودان؛ لا تقويم عطلات آلي"),
        ("GAP-SMTP", "الهوية", "Anonymous", "OTP عبر بريد خارجي", "IMPLEMENTED_NOT_VERIFIED", "SMTP معطل محلياً؛ لا شهادة تسليم خارجي"),
        ("GAP-GOOGLE", "الهوية", "Anonymous", "Google login خارجي", "IMPLEMENTED_NOT_VERIFIED", "لا اتصال Google حقيقي؛ المسار موجود"),
        ("GAP-SQL-RACE", "التزامن", "Concurrent staff", "سباق حجز/تحصيل متزامن على SQL Server", "IMPLEMENTED_NOT_VERIFIED", "اختبارات SQLite منفذة؛ لا تنفيذ sp_getapplock على SQL Server"),
        ("GAP-SQL-MIGRATE", "المخطط", "Developer", "تطبيق جميع migrations على SQL Server معزول", "IMPLEMENTED_NOT_VERIFIED", "فحص/توليد SQL لا يعادل تطبيقه؛ لا خادم محلي متاح"),
        ("GAP-DISCHARGE", "إعادة التقييم", "Senior", "Discharge يلغي الحجوزات ويغلق الخطة تلقائياً", "PARTIAL", "القرار محفوظ وReviewRequired؛ لا إلغاء أو تحويل الحالة تلقائياً"),
        ("GAP-OWNER-UI", "الصلاحيات", "Owner", "الوصول لجميع شاشات الإدارة مثل صلاحية API", "PARTIAL", "حارس الواجهة لا يمنح Owner التجاوز العام؛ تحليل كود دون PASS سلوكي"),
        ("GAP-LIVE-PROXY", "التحديث الفوري", "Staff", "SignalR/WebSocket عبر proxy العرض", "PARTIAL", "proxy يدعم HTTP؛ لا يمرر WebSocket؛ اختبارات realtime الأصلية منفصلة"),
    ]
    for sid, module, role, steps, impl, expected in gaps:
        rows.append(dict(scenario_id=sid, module=module, role=role, prerequisites="يتطلب ميزة/مزوداً أو قرار عمل خارج هذا التنفيذ",
            steps=steps, expected_result=expected, affected_records="لا سجلات فاسدة تُزرع لمحاكاة الميزة", priority="P1",
            implementation_status=impl, verification_status="NOT_EXECUTED_UNSUPPORTED" if impl == "UNSUPPORTED" else "NOT_EXECUTED",
            evidence="BUSINESS_ANALYSIS_AR.md#الفجوات-وقرارات-العمل-المطلوبة", seed_record_refs="N/A"))
    browser_path = ROOT.parent / "physical-therapy-project-Admin-Panel/tmp/business-demo-browser/results.json"
    guards_path = ROOT / ".tools/business-demo-guards.json"
    supplemental = []
    for source, destination, module in [(browser_path, "browser-verification.json", "Angular → real local API"),
                                         (guards_path, "guard-verification.json", "Development target guards")]:
        if not source.exists():
            raise FileNotFoundError("Execute the documented verification first: " + str(source))
        checks = json.loads(source.read_text(encoding="utf-8-sig"))
        (OUT / destination).write_text(json.dumps(checks, ensure_ascii=False, indent=2), encoding="utf-8")
        supplemental.extend(checks)
        for check in checks:
            rows.append(dict(scenario_id=check["id"], module=module, role=check.get("role", "Local fixture / actor described by ID"),
                prerequisites="الخادم والواجهة المعزولان؛ لا mock لاستجابات الأعمال" if module.startswith("Angular") else "ملفات guard fixture معزولة لا تحتوي أعمالاً",
                steps=check.get("route", check.get("detail", check["id"])),
                expected_result=check.get("detail", "واجهة محملة وطلبات أعمال فعلية ناجحة بلا page errors"),
                affected_records="Read-only demo business records" if module.startswith("Angular") else "None: refused before database resolution",
                priority="P0", implementation_status="IMPLEMENTED", verification_status=check["status"],
                evidence=f"DemoData/{DATASET}/{destination}; " + ("tools/verify-clinic-demo.cjs" if module.startswith("Angular") else "Tools/ClinicDemo/verify_guards.py"),
                seed_record_refs="manifest.json#/records" if module.startswith("Angular") else "N/A"))
    with (ROOT / "BUSINESS_SCENARIOS.csv").open("w", encoding="utf-8-sig", newline="") as output:
        writer = csv.DictWriter(output, fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)
    summary = {
        "dataset": DATASET, "anchor": manifest["anchor"],
        "backend_tests": dict(Counter(t["result"] for t in executed)),
        "matrix_verification": dict(Counter(r["verification_status"] for r in rows)),
        "matrix_rows": len(rows), "seed_checks": dict(Counter(c["status"] for c in manifest["verification"])),
        "supplemental_checks": dict(Counter(c["status"] for c in supplemental)),
        "trx_times": tree.find("t:Times", NS).attrib,
        "created_counts": manifest["createdCounts"], "business_fingerprint": manifest["businessFingerprint"],
        "tests": executed,
    }
    (OUT / "executed-evidence.json").write_text(json.dumps(summary, ensure_ascii=False, indent=2), encoding="utf-8")
    migration_files = sorted(p.name for p in (ROOT / "PTCenter.Infrastructure/Migrations").glob("*.cs") if not p.name.endswith(".Designer.cs") and not p.name.endswith("ModelSnapshot.cs"))
    inventory = {"controllers": sorted(p.relative_to(ROOT).as_posix() for p in (ROOT / "PTCenter.Api/Controllers").glob("*.cs")),
        "domain_entities": sorted(p.relative_to(ROOT).as_posix() for p in (ROOT / "PTCenter.Domain/Entities").rglob("*.cs")),
        "ef_configurations": sorted(p.relative_to(ROOT).as_posix() for p in (ROOT / "PTCenter.Infrastructure/Persistence/Configurations").glob("*.cs")),
        "migrations": migration_files, "migration_runtime": "Not applied to SQL Server; isolated SQLite uses current model",
        "frontend_routes": "../physical-therapy-project-Admin-Panel/src/app/app.routes.ts",
        "hosted_jobs": ["ClinicChangeDispatcher", "InboxDeliveryWorker"],
        "external_delivery": "Disabled; no SMTP/SMS/payment request was sent"}
    (OUT / "source-inventory.json").write_text(json.dumps(inventory, ensure_ascii=False, indent=2), encoding="utf-8")
    with sqlite3.connect(database.as_uri() + "?mode=ro", uri=True) as db:
        data_summary = {
            "appointment_status_counts": {dict(enumerate(["Pending", "Completed", "Cancelled", "NoShow", "InProgress"]))[status]: count
                                          for status, count in db.execute("SELECT Status,COUNT(*) FROM Appointments GROUP BY Status")},
            "today_appointments": db.execute("SELECT COUNT(*) FROM Appointments WHERE StartTime >= '2026-12-21 22:00:00' AND StartTime < '2026-12-22 22:00:00'").fetchone()[0],
            "first_appointment_utc": db.execute("SELECT MIN(StartTime) FROM Appointments").fetchone()[0],
            "last_appointment_utc": db.execute("SELECT MAX(StartTime) FROM Appointments").fetchone()[0],
            "reassessment_states": dict(db.execute("SELECT State,COUNT(*) FROM ReassessmentRequests GROUP BY State")),
            "finished_plans": db.execute("SELECT COUNT(*) FROM TreatmentPlans WHERE CompletedSessions=NumberOfSessions").fetchone()[0],
            "patient_receipts": str(sum((Decimal(str(r[0])) for r in db.execute("SELECT Amount FROM Payments WHERE Status='Paid' AND (PayerType='Patient' OR PayerType IS NULL)")), Decimal(0))),
            "insurer_receipts": str(sum((Decimal(str(r[0])) for r in db.execute("SELECT Amount FROM Payments WHERE Status='Paid' AND PayerType='Insurer'")), Decimal(0))),
            "note": "Receipt totals are actual payments; legacy assessment receipts have NULL PayerType. Appointment counts are persisted rows, not page-length estimates."
        }
    (OUT / "data-summary.json").write_text(json.dumps(data_summary, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({k: v for k, v in summary.items() if k not in ("tests", "created_counts")}, ensure_ascii=True))


if __name__ == "__main__":
    main()
