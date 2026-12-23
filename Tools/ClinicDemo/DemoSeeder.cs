using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PTCenter.Application.Contracts.Bookings;
using PTCenter.Application.Contracts.Doctor;
using PTCenter.Application.Contracts.Patients;
using PTCenter.Application.Contracts.Billing;
using PTCenter.Application.Interfaces;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;
using PTCenter.Infrastructure.Persistence;
using PTCenter.Infrastructure.Services;

namespace PTCenter.Demo;

public sealed class DemoSeeder(DemoHost host, DemoOptions options, DemoSecrets secrets)
{
    public DemoManifest Manifest { get; private set; } = File.Exists(options.ManifestPath)
        ? JsonSerializer.Deserialize<DemoManifest>(File.ReadAllText(options.ManifestPath), DemoOptions.JsonOptions)!
        : new() { Seed = options.Seed, Anchor = options.Anchor.ToString("yyyy-MM-dd"), Database = options.DatabasePath };
    private string Key(string suffix) => options.DatasetKey + "/" + suffix;
    private DemoAccount Actor(string role) => Manifest.Accounts.First(a => a.Role == role);
    private void Save() => DemoOptions.WriteJson(options.ManifestPath, Manifest);
    public async Task<T> InScope<T>(string actor, Func<IServiceProvider, Task<T>> action, DateTimeOffset? at = null)
    {
        if (at is {} instant) host.Clock.Now = instant;
        await using var scope = host.Services.CreateAsyncScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var account = Manifest.Accounts.SingleOrDefault(a => a.Id == actor);
        accessor.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, actor), new Claim(ClaimTypes.Role, account?.Role ?? "Ceo") }, "LocalDemo")) };
        try { return await action(scope.ServiceProvider); }
        finally { accessor.HttpContext = null; }
    }
    public Task<T> Read<T>(Func<ApplicationDbContext, Task<T>> action) => InScope("demo-read", sp => action(sp.GetRequiredService<ApplicationDbContext>()));
    private async Task Phase(string name, Func<Task> action)
    {
        if (Manifest.CompletedPhases.Contains(name)) return;
        Console.WriteLine("Seeding " + name + " …");
        await action(); Manifest.CompletedPhases.Add(name); Save();
    }
    public async Task Run()
    {
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            if (db.Database.ProviderName != "Microsoft.EntityFrameworkCore.Sqlite" ||
                Path.GetFullPath(db.Database.GetDbConnection().DataSource) != Path.GetFullPath(options.DatabasePath))
                throw new InvalidOperationException("Refusing an unexpected database provider or target.");
            await db.Database.EnsureCreatedAsync();
        }
        if (Manifest.BaselineCounts.Count == 0) { Manifest.BaselineCounts = await DemoVerifier.Counts(host); Save(); }
        if (!Manifest.Complete)
        {
            await Phase("catalog", Catalog);
            await Phase("patients", Patients);
            await Phase("assessments", Assessments);
            await Phase("courses", Courses);
            await Phase("clinical-events", ClinicalEvents);
            await Phase("reviews-and-rebooking", ReviewsAndRebooking);
            await Phase("insurance-claims-and-receipts", Insurance);
            Manifest.Records = await DemoVerifier.RecordIds(host, Manifest);
            var after = await DemoVerifier.Counts(host);
            Manifest.CreatedCounts = after.ToDictionary(p => p.Key, p => p.Value - Manifest.BaselineCounts.GetValueOrDefault(p.Key));
            Manifest.Complete = true; Save();
        }
        host.Clock.Now = options.Now;
        Manifest.Verification = await DemoVerifier.Verify(host, options, Manifest, secrets);
        var fingerprint = await DemoVerifier.Fingerprint(host, Manifest);
        if (Manifest.BusinessFingerprint != null && Manifest.BusinessFingerprint != fingerprint)
            Manifest.Verification.Add(new("SEED-REPLAY", "FAIL", "Existing demo business rows changed since the previous verified seed. They were not overwritten."));
        else
            Manifest.Verification.Add(new("SEED-REPLAY", Manifest.BusinessFingerprint == null ? "NOT_EXECUTED" : "PASS", Manifest.BusinessFingerprint == null ? "Initial business snapshot saved; rerun the identical command to compare it." : "Identical namespace rerun: row counts and the complete business fingerprint are unchanged."));
        Manifest.BusinessFingerprint ??= fingerprint;
        Save();
        var delivery = Path.Combine(options.Repository, "DemoData", options.DatasetKey); Directory.CreateDirectory(delivery);
        DemoOptions.WriteJson(Path.Combine(delivery, "manifest.json"), Manifest);
        if (Manifest.Verification.Any(c => c.Status == "FAIL")) throw new InvalidOperationException("Verification failed; inspect manifest.json. No database reset was performed.");
    }
    private async Task Catalog()
    {
        host.Clock.Now = DemoOptions.Local(options.Anchor.AddMonths(-9).AddDays(-14), 9);
        await InScope("demo-catalog", async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>(); var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var catalog = new List<(string User, string Name, string Role, Gender Gender)> {
                ("demo.ceo", "مينا رامي منصور", "Ceo", Gender.Male), ("demo.admin", "كريم عادل يوسف", "Admin", Gender.Male),
                ("demo.patient.audit", "???? ?????? ??????? ??????", "Patient", Gender.Male),
                ("demo.owner", "مريم سمير فؤاد", "Owner", Gender.Female),
                ("demo.reception.1", "سارة مصطفى علي", "Receptionist", Gender.Female), ("demo.reception.2", "أبانوب شفيق جرجس", "Receptionist", Gender.Male),
                ("demo.senior.male", "يوسف أشرف فؤاد", "Senior", Gender.Male), ("demo.senior.female", "منى عاطف سمير", "Senior", Gender.Female)
            };
            string[] names = ["أحمد محمد حسن", "مريم عادل فوزي", "محمود سامح إبراهيم", "دينا شريف عادل", "عمر خالد حسين", "نور أحمد يوسف", "أبانوب هاني شفيق", "هبة طارق مصطفى"];
            for (var i = 0; i < 8; i++) catalog.Add(($"demo.doctor.{i + 1:00}", names[i], "Doctor", i % 2 == 0 ? Gender.Male : Gender.Female));
            foreach (var (userName, name, role, gender) in catalog)
            {
                var user = await users.FindByNameAsync(userName);
                if (user == null)
                {
                    user = new() { Id = options.DatasetKey + "-" + userName, UserName = userName, FullName = name, Gender = gender,
                        Email = userName + "@example.invalid", EmailConfirmed = true, PhoneNumber = "010900090" + catalog.FindIndex(x => x.User == userName).ToString("00"), BirthDate = new(1984, 6, 15) };
                    Require((await users.CreateAsync(user, secrets.Password)).Succeeded, "Demo Identity creation failed.");
                    Require((await users.AddToRoleAsync(user, role)).Succeeded, "Demo role assignment failed.");
                }
                if (!Manifest.Accounts.Any(a => a.Id == user.Id)) Manifest.Accounts.Add(new(userName, user.Id, role, name));
                if (role is "Doctor" or "Senior" && !await db.DoctorSchedules.AnyAsync(s => s.DoctorId == user.Id))
                    foreach (var day in new[] {0, 1, 2, 3, 4, 6}) db.DoctorSchedules.Add(new() { DoctorId = user.Id, DayOfWeek = day, StartTime = new(9, 0), EndTime = new(21, 0), CreatedBy = user.Id });
            }
            for (var i = 1; i <= 6; i++) if (!await db.Rooms.AnyAsync(r => r.Name == "غرفة تدريب " + i))
                db.Rooms.Add(new() { Name = "غرفة تدريب " + i, Capacity = i == 1 ? 1 : 2, IsActive = i != 6 });
            foreach (var name in new[] { "شركة النيل للتأمين التجريبي", "شركة الدلتا للرعاية التجريبية", "شركة الأمان للتأمين التجريبي" })
                if (!await db.InsuranceCompanies.AnyAsync(c => c.Name == name)) db.InsuranceCompanies.Add(new() { Name = name, Hotline = "19000", IsActive = true });
            await db.SaveChangesAsync(); return true;
        }); Save();
    }
    private async Task Patients()
    {
        string[] male = ["أحمد", "محمود", "يوسف", "أبانوب", "مينا", "محمد", "عمر", "كريم", "طارق", "شريف"];
        string[] female = ["مريم", "سارة", "منى", "نور", "آية", "دينا", "رنا", "هبة", "ياسمين", "نهى"];
        string[] families = ["محمد حسن", "عادل فوزي", "سامح إبراهيم", "مصطفى علي", "شفيق جرجس", "عاطف سمير", "أشرف فؤاد", "خالد حسين", "هاني منصور", "عماد لطفي", "سمير ناجي", "نبيل عادل"];
        var companies = await Read(db => db.InsuranceCompanies.OrderBy(c => c.Id).Select(c => c.Id).ToListAsync());
        for (var n = 1; n <= options.Patients; n++)
        {
            var random = new Random(unchecked(options.Seed + n * 7919)); var gender = n % 2 == 0 ? Gender.Male : Gender.Female;
            var insured = n % 3 == 0 || n == 14; var name = (gender == Gender.Male ? male : female)[(n / 2) % 10] + " " + families[(n - 1) / 10 % families.Length];
            var registrationDay = FirstDay(n).AddDays(-10);
            if (n > 20 && registrationDay > options.Anchor.AddDays(-14)) registrationDay = options.Anchor.AddDays(-14);
            var registered = DemoOptions.Local(registrationDay, 9);
            var request = new CreatePatientRequest { IdempotencyKey = Key($"patient-{n:000}"), FullName = name, Gender = gender,
                BirthDate = options.Anchor.AddYears(-20 - random.Next(55)).ToDateTime(TimeOnly.MinValue), PhoneNumber = $"010900{n:00000}",
                Email = $"demo.patient.{n:000}@example.invalid", EmergencyContact = $"011900{n:00000}", PaymentType = insured ? "Insurance" : "Cash",
                InsuranceCompanyId = insured ? companies[n % companies.Count] : null,
                InsuranceDetails = insured ? new() { Status = n == 14 ? InsuranceStatus.Pending : n == 18 ? InsuranceStatus.Expired : InsuranceStatus.Approved,
                    CopayPercentage = n % 9 == 0 ? 0 : n % 6 == 0 ? 20 : 50, ApprovedSessions = n == 90 ? 8 : 24,
                    MemberId = $"DEMO-{options.Seed}-{n:000}", Employer = "مؤسسة تدريب افتراضية" } : null };
            host.Usernames.Requested = $"demo.patient.{n:000}";
            var patient = await InScope(Actor("Receptionist").Id, async sp =>
            {
                var result = await sp.GetRequiredService<IPatientService>().AddAsync(request);
                Require(result.IsSuccess, "Patient registration failed for ordinal " + n + ": " + result.Error);
                return result.Value;
            }, registered);
            host.Usernames.Requested = null;
            if (!Manifest.Stories.Any(s => s.PatientId == patient.Id))
                Manifest.Stories.Add(new() { Ordinal = n, PatientId = patient.Id, UserId = patient.ApplicationUserId, Name = name,
                    Story = n <= 10 ? "new-no-bookings" : n <= 20 ? "open-assessment" : n <= 45 ? "completed-course" : n is >= 106 and <= 110 ? "unpaid-upcoming" : n is >= 116 and <= 120 ? "multiple-courses" : "active-mixed",
                    DoctorId = Manifest.Accounts.Single(a => a.UserName == $"demo.doctor.{((n / 2) % 4) * 2 + (gender == Gender.Male ? 1 : 2):00}").Id,
                    SeniorId = Manifest.Accounts.Single(a => a.UserName == (gender == Gender.Male ? "demo.senior.male" : "demo.senior.female")).Id });
            Manifest.Link("PAT-001", "Patients", patient.Id);
            if (n <= 10) Manifest.Link("PAT-NEW", "Patients", patient.Id);
            Save();
        }
    }
    private DateOnly FirstDay(int n) => n <= 20 ? options.Anchor.AddDays(n <= 10 ? 0 : n == 13 ? -1 : n <= 12 ? 0 : n - 12) :
        n <= 45 ? options.Anchor.AddMonths(-9).AddDays(14 + (n * 7 % 140)) :
        n is >= 106 and <= 110 ? options.Anchor.AddDays(4 + (n - 106) * 7) :
        n >= 116 ? options.Anchor.AddDays(-60) : n == 90 ? options.Anchor.AddDays(-60) :
        n is >= 80 and <= 89 ? options.Anchor.AddDays(-45) : options.Anchor.AddDays(-15);
    private static DateOnly OpenDay(DateOnly day) => day.DayOfWeek == DayOfWeek.Friday ? day.AddDays(1) : day;
    private async Task<(DateTimeOffset Start, int Room)> Reserve(string clinician, DateOnly wanted, int room, int preferredHour)
    {
        // Reading current reservations makes interrupted runs resumable and avoids touching unrelated rows.
        var day = OpenDay(wanted);
        for (var attempt = 0; attempt < 20; attempt++, day = OpenDay(day.AddDays(1)))
        {
            var capacity = await Read(db => db.Rooms.Where(r => r.Id == room && r.IsActive).Select(r => r.Capacity).SingleAsync());
            for (var j = 0; j < 12; j++)
            {
                var hour = 9 + ((preferredHour - 9 + j) % 12); var start = DemoOptions.Local(day, hour); var utc = start.UtcDateTime; var end = utc.AddHours(1);
                var free = await Read(db => db.Appointments.Where(a => a.StartTime < end && a.EndTime > utc && a.Status != AppointmentStatus.Cancelled && a.Status != AppointmentStatus.NoShow)
                    .Select(a => new { a.DoctorId, a.SeniorId, a.RoomId }).ToListAsync());
                if (!free.Any(a => a.DoctorId == clinician || a.SeniorId == clinician) && free.Count(a => a.RoomId == room) < capacity) return (start, room);
            }
        }
        throw new InvalidOperationException("No safe demo slot found. No conflicting row was inserted.");
    }
    private async Task<BookingReceipt> Book(string key, BookingRequest request, DateTimeOffset createdAt)
    {
        var exists = await Read(db => db.BookingBatches.AnyAsync(b => b.IdempotencyKey == key));
        if (exists) return await InScope(Actor("Receptionist").Id, sp => sp.GetRequiredService<BookingService>().ReceiptAsync(key));
        request.IdempotencyKey = key;
        return await InScope(Actor("Receptionist").Id, async sp =>
        {
            var service = sp.GetRequiredService<BookingService>(); var preview = await service.PreviewAsync(request);
            Require(preview.CanSave, "Invalid demo preview " + key + ": " + string.Join(',', preview.Errors.Concat(preview.Appointments.SelectMany(a => a.Conflicts))));
            return await service.CreateAsync(request);
        }, createdAt);
    }
    private async Task Assessments()
    {
        var room = await Read(db => db.Rooms.Where(r => r.Name == "غرفة تدريب 1").Select(r => r.Id).SingleAsync());
        foreach (var story in Manifest.Stories.Where(s => s.Ordinal > 10))
        {
            var n = story.Ordinal; var key = Key($"assessment-{n:000}");
            var existing = await Read(db => db.BookingBatches.AnyAsync(b => b.IdempotencyKey == key));
            BookingReceipt receipt;
            if (existing) receipt = await Book(key, new(), options.Now);
            else
            {
                var day = n <= 20 ? FirstDay(n) : FirstDay(n).AddDays(-7);
                if (n > 20 && day > options.Anchor.AddDays(-7)) day = options.Anchor.AddDays(-7);
                var slot = await Reserve(story.SeniorId, day, room, n == 11 ? 11 : n == 12 ? 12 : 9 + n % 10);
                var insured = await Read(db => db.Patients.Where(p => p.Id == story.PatientId).Select(p => p.PaymentType == "Insurance").SingleAsync());
                var paid = !insured && n % 4 != 0;
                receipt = await Book(key, new() { PatientId = story.PatientId, ClinicianId = story.SeniorId, RoomId = room, StartsAt = [slot.Start],
                    AssessmentCharge = paid ? "Paid" : "Free", UnitPrice = paid ? 200 : 0, Deposit = paid ? 200 : 0, PaymentMethod = paid ? PaymentMethod.Cash : null }, slot.Start.AddDays(-2) > options.Now ? options.Now : slot.Start.AddDays(-2));
            }
            story.AssessmentAppointmentId = receipt.Appointments.Single().Id;
            Track(story, receipt); Manifest.Link("ASM-BOOK", "Appointments", story.AssessmentAppointmentId.Value);
            if (n <= 20) { Manifest.Link("ASM-OPEN", "Patients", story.PatientId); Save(); continue; }
            var plan = await Read(db => db.Assessments.Where(a => a.AppointmentId == story.AssessmentAppointmentId).Select(a => a.TreatmentPlan == null ? null : (int?)a.TreatmentPlan.Id).SingleOrDefaultAsync());
            if (plan == null)
            {
                var start = receipt.Appointments.Single().StartTime;
                await InScope(Actor("Receptionist").Id, async sp => { await sp.GetRequiredService<BookingService>().TransitionAsync(story.AssessmentAppointmentId.Value, AppointmentStatus.InProgress); return true; }, start);
                var completed = await InScope(story.SeniorId, sp => sp.GetRequiredService<BookingService>().CompleteAssessmentAsync(new() {
                    AppointmentId = story.AssessmentAppointmentId.Value, Diagnosis = "بيانات تدريبية: تقييم متابعة علاج طبيعي للحالة " + n,
                    NumberOfSessions = n <= 45 || n >= 116 ? 8 : 12, FrequencyPerWeek = 3, DoctorId = story.DoctorId,
                    TreatmentType = "PhysicalTherapy", Exercises = "محتوى سريري تجريبي للاختبار؛ ليس إرشاداً علاجياً." }, story.SeniorId, false), start.AddMinutes(45));
                plan = completed.Id;
                await InScope(Actor("Receptionist").Id, async sp => { await sp.GetRequiredService<BookingService>().TransitionAsync(story.AssessmentAppointmentId.Value, AppointmentStatus.Completed); return true; }, start.AddMinutes(55));
            }
            story.PlanId = plan; if (!story.PlanIds.Contains(plan.Value)) story.PlanIds.Add(plan.Value);
            story.AssessmentId = await Read(db => db.Assessments.Where(a => a.AppointmentId == story.AssessmentAppointmentId).Select(a => a.Id).SingleAsync());
            Manifest.Link("ASM-SIGN", "Assessments", story.AssessmentId.Value); Manifest.Link("PLAN-001", "TreatmentPlans", plan.Value); Save();
        }
    }
    private void Track(PatientStory story, BookingReceipt receipt)
    {
        foreach (var a in receipt.Appointments) if (!story.AppointmentIds.Contains(a.Id)) story.AppointmentIds.Add(a.Id);
        foreach (var i in receipt.InvoiceIds) if (!story.InvoiceIds.Contains(i)) story.InvoiceIds.Add(i);
    }
    private async Task Courses()
    {
        var rooms = await Read(db => db.Rooms.Where(r => r.IsActive && r.Capacity == 2).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync());
        foreach (var story in Manifest.Stories.Where(s => s.PlanId != null))
        {
            var n = story.Ordinal; var key = Key($"course-{n:000}");
            var exists = await Read(db => db.BookingBatches.AnyAsync(b => b.IdempotencyKey == key));
            BookingReceipt receipt;
            if (exists) receipt = await Book(key, new(), options.Now);
            else
            {
                var room = rooms[n % rooms.Count]; var starts = new List<DateTimeOffset>(); var count = n <= 45 || n >= 116 || n == 90 ? 8 : 10;
                for (var j = 0; j < count; j++) starts.Add((await Reserve(story.DoctorId, FirstDay(n).AddDays(j * 3), room, n is >= 50 and <= 52 && j == 5 ? 12 : 9 + n % 12)).Start);
                var insured = await Read(db => db.Patients.Where(p => p.Id == story.PatientId).Select(p => p.PaymentType == "Insurance").SingleAsync());
                var request = new BookingRequest { PatientId = story.PatientId, ClinicianId = story.DoctorId, RoomId = room, TreatmentPlanId = story.PlanId,
                    StartsAt = starts, PricingMode = insured || n % 2 == 0 ? "Package" : "PerSession", UnitPrice = n % 11 == 0 ? 333.33m : 250 + n % 6 * 25,
                    DiscountType = !insured && n % 5 == 0 ? "Percent" : "None", DiscountValue = !insured && n % 5 == 0 ? 7.5m : 0 };
                receipt = await Book(key, request, starts.Min().AddDays(-1));
            }
            Track(story, receipt); Manifest.Link("BOOK-BULK", "BookingBatches", await Read(db => db.BookingBatches.Where(b => b.IdempotencyKey == key).Select(b => b.Id).SingleAsync()));
            foreach (var a in receipt.Appointments) Manifest.Link("BOOK-BULK", "Appointments", a.Id);
            if (n <= 45 || n % 5 == 0 && n is not (>= 106 and <= 110))
            {
                var due = receipt.RemainingAmount;
                if (due > 0) await InScope(Actor("Receptionist").Id, sp => sp.GetRequiredService<BookingService>().CollectAsync(key,
                    new(Key($"paid-course-{n:000}"), due, n % 2 == 0 ? PaymentMethod.Visa : PaymentMethod.Cash)), receipt.Appointments.Min(a => a.StartTime).AddHours(-2));
                Manifest.Link("FIN-FULL", "Patients", story.PatientId);
            }
            else Manifest.Link(n is >= 106 and <= 110 ? "FIN-UNPAID" : "FIN-PARTIAL", "Patients", story.PatientId);
            Save();
        }
    }
    private async Task EnsureCoverage(int id, DateTimeOffset at)
    {
        await InScope(Actor("Receptionist").Id, async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>(); var gate = await new CourseFinanceService(db).GateAsync(id);
            if (!gate.CanStart && gate.AdditionalPaymentRequired > 0)
                await new CourseFinanceService(db).CollectForAppointmentAsync(id, new(Key("visit-pay-" + id), gate.AdditionalPaymentRequired, id % 2 == 0 ? PaymentMethod.EWallet : PaymentMethod.Cash));
            return true;
        }, at);
    }
    private async Task ClinicalEvents()
    {
        var appointments = await Read(db => db.Appointments.AsNoTracking().Include(a => a.TreatmentPlanSession).OrderBy(a => a.StartTime).ThenBy(a => a.Id).ToListAsync());
        foreach (var a in appointments)
        {
            var story = Manifest.Stories.SingleOrDefault(s => s.PatientId == a.PatientId); if (story == null) continue;
            var start = new DateTimeOffset(DateTime.SpecifyKind(a.StartTime, DateTimeKind.Utc));
            var past = start.AddMinutes(60) <= options.Now;
            if (a.AppointmentType == "Assessment")
            {
                if (story.Ordinal is 11 or 12 or 13 && a.ActualCheckIn == null)
                {
                    await InScope(Actor("Receptionist").Id, async sp => { await sp.GetRequiredService<BookingService>().TransitionAsync(a.Id, AppointmentStatus.InProgress); return true; }, start);
                    if (story.Ordinal != 12) await InScope(Actor("Receptionist").Id, async sp => { await sp.GetRequiredService<BookingService>().TransitionAsync(a.Id, AppointmentStatus.Completed); return true; }, start.AddMinutes(55));
                }
                continue;
            }
            if (a.Status is AppointmentStatus.Cancelled or AppointmentStatus.NoShow || a.ActualCheckOut != null) continue;
            var number = a.TreatmentPlanSession!.SessionNumber;
            if (number == 4 && story.Ordinal > 45 && story.Ordinal % 7 == 0)
            {
                await InScope(Actor("Receptionist").Id, async sp => { await sp.GetRequiredService<BookingService>().CloseUnattendedAsync(a.Id, false,
                    new(Key("cancel-" + a.Id), "اعتذار المريض؛ بيانات تدريبية."), Actor("Receptionist").Id); return true; }, start.AddHours(-2));
                Manifest.Link("ATT-CANCEL", "Appointments", a.Id); continue;
            }
            if (!past) continue;
            if (number == 5 && story.Ordinal > 45 && story.Ordinal % 9 == 0)
            {
                await InScope(Actor("Receptionist").Id, async sp => { await sp.GetRequiredService<BookingService>().CloseUnattendedAsync(a.Id, true,
                    new(Key("noshow-" + a.Id), "لم يحضر المريض؛ بيانات تدريبية."), Actor("Receptionist").Id); return true; }, start.AddMinutes(65));
                Manifest.Link("ATT-NOSHOW", "Appointments", a.Id); continue;
            }
            await EnsureCoverage(a.Id, start.AddMinutes(-5));
            if (a.ActualCheckIn == null) await InScope(Actor("Receptionist").Id, async sp => { await sp.GetRequiredService<BookingService>().TransitionAsync(a.Id, AppointmentStatus.InProgress); return true; }, start);
            var todaySpecial = story.Ordinal is >= 50 and <= 52 && number == 6 && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, ClinicCalendar.Zone).DateTime) == options.Anchor;
            if (todaySpecial && story.Ordinal == 51) { Manifest.Link("ATT-ARRIVED", "Appointments", a.Id); continue; }
            if (a.TreatmentStartedAt == null) await InScope(story.DoctorId, sp => sp.GetRequiredService<DoctorWorkspaceService>().StartAsync(a.Id, story.DoctorId, false), start);
            if (todaySpecial && story.Ordinal == 50) { Manifest.Link("CLIN-ACTIVE", "Appointments", a.Id); continue; }
            var version = await Read(db => db.TreatmentSessionRecords.Where(r => r.AppointmentId == a.Id).Select(r => r.Version).SingleAsync());
            if (a.TreatmentEndedAt == null) await InScope(story.DoctorId, sp => sp.GetRequiredService<DoctorWorkspaceService>().SaveAsync(a.Id,
                new(version, $"سجل تجريبي للجلسة {number}: متابعة الحالة وتوثيق الاستجابة.", "تغيرات حالة تجريبية موثقة.", "استجابة تجريبية مسجلة.", "علاج طبيعي موثق لأغراض اختبار النظام فقط."), story.DoctorId, false, true), start.AddMinutes(50));
            if (todaySpecial && story.Ordinal == 52) { Manifest.Link("ATT-AWAITING-CHECKOUT", "Appointments", a.Id); continue; }
            await InScope(Actor("Receptionist").Id, async sp => { await sp.GetRequiredService<BookingService>().TransitionAsync(a.Id, AppointmentStatus.Completed); return true; }, start.AddMinutes(55));
            Manifest.Link("CLIN-COMPLETE", "Appointments", a.Id);
        }
        Save();
    }
    private async Task ReviewsAndRebooking()
    {
        foreach (var story in Manifest.Stories.Where(s => s.Ordinal is >= 67 and <= 74 || s.Ordinal is >= 116 and <= 120))
        {
            var related = await Read(db => db.Appointments.Where(a => a.PatientId == story.PatientId && a.TreatmentEndedAt != null).OrderBy(a => a.StartTime).Select(a => a.Id).FirstOrDefaultAsync());
            if (related == 0) continue;
            var at = DemoOptions.Local(story.Ordinal >= 116 ? options.Anchor.AddDays(-30) : options.Anchor.AddDays(-1), 16);
            var review = await InScope(story.DoctorId, sp => sp.GetRequiredService<ReassessmentService>().RequestAsync(related,
                new(Key("review-" + story.Ordinal), "PlanReview", "طلب متابعة تجريبي لمراجعة الخطة وتوثيق القرار.", "Continue"), story.DoctorId, false), at);
            if (!story.ReassessmentIds.Contains(review.Id)) story.ReassessmentIds.Add(review.Id);
            if (story.Ordinal is 67 or 68 or 69) { Manifest.Link("REA-REQUESTED", "ReassessmentRequests", review.Id); Save(); continue; }
            if (review.State == "Requested") review = await InScope(story.SeniorId, sp => sp.GetRequiredService<ReassessmentService>().StartAsync(review.Id, new(review.Version), story.SeniorId, false), at.AddMinutes(5));
            if (story.Ordinal is 70 or 71) { Manifest.Link("REA-INREVIEW", "ReassessmentRequests", review.Id); Save(); continue; }
            if (story.Ordinal == 74)
            {
                if (review.State != "Cancelled") review = await InScope(story.SeniorId, sp => sp.GetRequiredService<ReassessmentService>().CancelAsync(review.Id, new(review.Version, "إلغاء متابعة تجريبية بعد مراجعة الطلب."), story.SeniorId), at.AddMinutes(20));
                Manifest.Link("REA-CANCELLED", "ReassessmentRequests", review.Id); Save(); continue;
            }
            var decision = story.Ordinal >= 116 ? "Revise" : story.Ordinal == 73 ? "Discharge" : "Continue";
            if (review.State != "Completed") review = await InScope(story.SeniorId, sp => sp.GetRequiredService<ReassessmentService>().CompleteAsync(review.Id,
                new(review.Version, "ملاحظات متابعة تجريبية وقرار سريري موثق للاختبار.", decision, "تشخيص متابعة تجريبي", story.DoctorId, 10, 3, "PhysicalTherapy", "تمارين تجريبية ليست إرشاداً علاجياً."), story.SeniorId, false), at.AddMinutes(30));
            Manifest.Link("REA-COMPLETE", "ReassessmentRequests", review.Id);
            if (review.RevisedPlanId is int revised)
            {
                if (!story.PlanIds.Contains(revised)) story.PlanIds.Add(revised);
                var room = await Read(db => db.Rooms.Where(r => r.IsActive && r.Capacity == 2).OrderBy(r => r.Id).Select(r => r.Id).FirstAsync());
                var key = Key("revised-course-" + story.Ordinal);
                if (!await Read(db => db.BookingBatches.AnyAsync(b => b.IdempotencyKey == key)))
                {
                    var starts = new List<DateTimeOffset>(); for (var j = 0; j < 6; j++) starts.Add((await Reserve(story.DoctorId, options.Anchor.AddDays(3 + j * 3), room, 16)).Start);
                    Track(story, await Book(key, new() { PatientId = story.PatientId, ClinicianId = story.DoctorId, RoomId = room, TreatmentPlanId = revised,
                        StartsAt = starts, PricingMode = "Package", UnitPrice = 350 }, at.AddDays(1)));
                }
                Manifest.Link("PLAN-MULTIPLE", "Patients", story.PatientId);
            }
            Save();
        }
        foreach (var ordinal in new[] { 56, 63 })
        {
            var story = Manifest.Stories.Single(s => s.Ordinal == ordinal); var key = Key("rebooking-" + ordinal);
            if (await Read(db => db.BookingBatches.AnyAsync(b => b.IdempotencyKey == key))) continue;
            var room = await Read(db => db.Rooms.Where(r => r.IsActive && r.Capacity == 2).OrderBy(r => r.Id).Select(r => r.Id).LastAsync());
            var slot = await Reserve(story.DoctorId, options.Anchor.AddDays(31), room, 15);
            var receipt = await Book(key, new() { PatientId = story.PatientId, ClinicianId = story.DoctorId, TreatmentPlanId = story.PlanId, RoomId = room, StartsAt = [slot.Start] }, options.Now);
            Track(story, receipt); Manifest.Link(ordinal == 56 ? "ATT-CANCEL-REBOOK" : "ATT-NOSHOW-REBOOK", "Appointments", receipt.Appointments.Single().Id); Save();
        }
    }
    private async Task Insurance()
    {
        var patientIds = Manifest.Stories.Select(s => s.PatientId).ToArray();
        var groups = await Read(async db =>
        {
            var rows = await (from i in db.Invoices join a in db.TreatmentCourseAgreements on i.CourseAgreementId equals a.Id
                where patientIds.Contains(i.PatientId) && i.DeliveredAt != null && i.InsuranceAmount > 0 && i.Type == InvoiceType.Session
                select new { i.Id, i.DeliveredAt, a.InsuranceCompanyId }).ToListAsync();
            return rows.GroupBy(i => new { Company = i.InsuranceCompanyId!.Value, Month = InsuranceFinanceService.MonthOf(i.DeliveredAt!.Value) })
                .Select(g => (g.Key.Company, g.Key.Month, Invoices: g.Select(i => i.Id).Order().ToArray(), Last: g.Max(i => i.DeliveredAt!.Value))).OrderBy(g => g.Month).ThenBy(g => g.Company).ToList();
        });
        foreach (var g in groups)
        {
            var received = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(g.Last, DateTimeKind.Utc), ClinicCalendar.Zone)).AddDays(1);
            if (received > options.Anchor) received = options.Anchor;
            var at = received == options.Anchor ? options.Now : DemoOptions.Local(received, 17);
            await InScope(Actor("Ceo").Id, async sp =>
            {
                var db = sp.GetRequiredService<ApplicationDbContext>(); var finance = new InsuranceFinanceService(db, host.Clock);
                var suffix = $"{g.Company}-{g.Month}";
                var submitted = await finance.SubmitMonthlyAsync(new(Key("claim-" + suffix), g.Company, g.Month, g.Invoices, "DEMO-" + suffix), Actor("Ceo").Id, CancellationToken.None);
                Manifest.Link("INS-SUBMIT", "InsuranceClaimSubmissions", submitted.Id);
                var receiptKey = Key("cheque-" + suffix);
                var already = await db.InsuranceChequeReceipts.AnyAsync(c => c.IdempotencyKey == receiptKey);
                if (!already)
                {
                    var amount = g.Company % 2 == 0 ? submitted.Amount : decimal.Round(submitted.Amount / 2, 2, MidpointRounding.AwayFromZero);
                    var request = new ChequeRequest { IdempotencyKey = receiptKey, CompanyId = g.Company, ServiceMonths = [g.Month],
                        ClaimIds = submitted.ClaimIds.ToArray(), ChequeNumber = "DEMO-" + suffix, BankName = "بنك تجريبي مصري", Amount = amount, ReceivedOn = received, Notes = "بيانات تدريبية؛ لا توجد معاملة مصرفية حقيقية." };
                    request.ExpectedAllocationHash = (await finance.PreviewAsync(request, CancellationToken.None)).Hash;
                    var saved = await finance.RecordChequeAsync(request, Actor("Ceo").Id, CancellationToken.None);
                    Manifest.Link("INS-CHEQUE", "InsuranceChequeReceipts", saved.Id);
                }
                return true;
            }, at); Save();
        }
    }
    public static void Require(bool condition, string detail) { if (!condition) throw new InvalidOperationException(detail); }
}
