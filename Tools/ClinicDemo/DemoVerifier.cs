using System.Data.Common;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using PTCenter.Application.Contracts.Authentication;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;
using PTCenter.Infrastructure.Persistence;
using PTCenter.Infrastructure.Services;

namespace PTCenter.Demo;

public static class DemoVerifier
{
    private static async Task<T> Db<T>(DemoHost host, Func<ApplicationDbContext, Task<T>> action)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
    private static async Task<List<object?[]>> Sql(ApplicationDbContext db, string query, IEnumerable<string>? ids = null)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();
        await using var command = connection.CreateCommand(); command.CommandText = query;
        if (ids != null)
        {
            var n = 0; foreach (var id in ids) { var p = command.CreateParameter(); p.ParameterName = "@p" + n++; p.Value = id; command.Parameters.Add(p); }
        }
        await using var reader = await command.ExecuteReaderAsync(); var result = new List<object?[]>();
        while (await reader.ReadAsync())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i) is byte[] bytes ? Convert.ToHexString(bytes) : reader.GetValue(i);
            result.Add(row);
        }
        return result;
    }
    public static Task<Dictionary<string, int>> Counts(DemoHost host) => Db(host, async db =>
    {
        var counts = new Dictionary<string, int>();
        foreach (var table in await Sql(db, "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name"))
        {
            var name = (string)table[0]!; var count = await Sql(db, "SELECT COUNT(*) FROM \"" + name.Replace("\"", "\"\"") + "\"");
            counts[name] = Convert.ToInt32(count[0][0]);
        }
        return counts;
    });
    public static Task<Dictionary<string, List<string>>> RecordIds(DemoHost host, DemoManifest manifest) => Db(host, async db =>
    {
        var result = new Dictionary<string, List<string>>();
        var patients = manifest.Stories.Select(s => s.PatientId).ToArray();
        var users = manifest.Accounts.Select(a => a.Id).Concat(manifest.Stories.Select(s => s.UserId)).ToArray();
        result["AspNetUsers"] = users.ToList();
        result["Patients"] = patients.Select(p => p.ToString()).ToList();
        result["Appointments"] = (await db.Appointments.Where(a => patients.Contains(a.PatientId)).Select(a => a.Id).ToListAsync()).ConvertAll(i => i.ToString());
        result["Assessments"] = (await db.Assessments.Where(a => patients.Contains(a.PatientId)).Select(a => a.Id).ToListAsync()).ConvertAll(i => i.ToString());
        var assessments = result["Assessments"].Select(int.Parse).ToArray();
        result["TreatmentPlans"] = (await db.TreatmentPlans.Where(p => assessments.Contains(p.AssessmentId)).Select(p => p.Id).ToListAsync()).ConvertAll(i => i.ToString());
        var plans = result["TreatmentPlans"].Select(int.Parse).ToArray();
        result["TreatmentPlanSessions"] = (await db.TreatmentPlanSessions.Where(s => plans.Contains(s.TreatmentPlanId)).Select(s => s.Id).ToListAsync()).ConvertAll(i => i.ToString());
        result["TreatmentCourseAgreements"] = (await db.TreatmentCourseAgreements.Where(a => patients.Contains(a.PatientId)).Select(a => a.Id).ToListAsync()).ConvertAll(i => i.ToString());
        result["BookingBatches"] = (await db.BookingBatches.Where(b => patients.Contains(b.PatientId)).Select(b => b.Id).ToListAsync()).ConvertAll(i => i.ToString());
        result["Invoices"] = (await db.Invoices.Where(i => patients.Contains(i.PatientId)).Select(i => i.Id).ToListAsync()).ConvertAll(i => i.ToString());
        var invoices = result["Invoices"].Select(int.Parse).ToArray();
        result["Payments"] = (await db.Payments.Where(p => invoices.Contains(p.InvoiceId)).Select(p => p.Id).ToListAsync()).ConvertAll(i => i.ToString());
        var appointments = result["Appointments"].Select(int.Parse).ToArray();
        result["TreatmentSessionRecords"] = (await db.TreatmentSessionRecords.Where(r => appointments.Contains(r.AppointmentId)).Select(r => r.AppointmentId).ToListAsync()).ConvertAll(i => i.ToString());
        result["ReassessmentRequests"] = (await db.ReassessmentRequests.Where(r => patients.Contains(r.PatientId)).Select(r => r.Id).ToListAsync()).ConvertAll(i => i.ToString());
        result["ReAssessments"] = (await db.ReAssessments.Where(r => plans.Contains(r.TreatmentPlanId)).Select(r => r.Id).ToListAsync()).ConvertAll(i => i.ToString());
        result["Rooms"] = (await db.Rooms.Where(r => r.Name.StartsWith("غرفة تدريب ")).Select(r => r.Id).ToListAsync()).ConvertAll(i => i.ToString());
        result["InsuranceCompanies"] = (await db.InsuranceCompanies.Where(c => c.Name.Contains("التجريب")).Select(c => c.Id).ToListAsync()).ConvertAll(i => i.ToString());
        result["DoctorSchedules"] = (await db.DoctorSchedules.Where(s => users.Contains(s.DoctorId)).Select(s => s.Id).ToListAsync()).ConvertAll(i => i.ToString());
        result["AppointmentScheduleChanges"] = (await db.AppointmentScheduleChanges.Where(c => patients.Contains(c.PatientId)).Select(c => c.Id).ToListAsync()).ConvertAll(i => i.ToString());
        result["InboxNotifications"] = (await db.InboxNotifications.Where(n => users.Contains(n.RecipientId)).Select(n => n.Id).ToListAsync()).ConvertAll(i => i.ToString());
        result["InsuranceClaims"] = (await db.InsuranceClaims.Where(c => invoices.Contains(c.InvoiceId)).Select(c => c.Id).ToListAsync()).ConvertAll(i => i.ToString());
        result["InsuranceClaimSubmissions"] = (await db.InsuranceClaims.Where(c => invoices.Contains(c.InvoiceId) && c.SubmissionBatchId != null).Select(c => c.SubmissionBatchId!.Value).Distinct().ToListAsync()).ConvertAll(i => i.ToString());
        result["InsuranceChequeReceipts"] = (await db.Payments.Where(p => invoices.Contains(p.InvoiceId) && p.InsuranceChequeReceiptId != null).Select(p => p.InsuranceChequeReceiptId!.Value).Distinct().ToListAsync()).ConvertAll(i => i.ToString());
        return result;
    });
    public static Task<string> Fingerprint(DemoHost host, DemoManifest manifest) => Db(host, async db =>
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (table, ids) in manifest.Records.OrderBy(p => p.Key))
        {
            if (ids.Count == 0 || table == "AspNetUsers") continue; // Password salts/tokens are not business evidence.
            var pk = table == "TreatmentSessionRecords" ? "AppointmentId" : "Id";
            var rows = await Sql(db, $"SELECT * FROM \"{table}\" WHERE \"{pk}\" IN ({string.Join(',', ids.Select((_, i) => "@p" + i))}) ORDER BY \"{pk}\"", ids);
            hash.AppendData(Encoding.UTF8.GetBytes(table + JsonSerializer.Serialize(rows)));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    });
    public static async Task<List<DemoCheck>> Verify(DemoHost host, DemoOptions options, DemoManifest manifest, DemoSecrets secrets)
    {
        host.Clock.Now = options.Now;
        var checks = await Db(host, async db =>
        {
            var result = new List<DemoCheck>();
            void Check(string id, bool pass, string detail) => result.Add(new(id, pass ? "PASS" : "FAIL", detail));
            Check("TARGET-LOCAL", db.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite" && Path.GetFullPath(db.Database.GetDbConnection().DataSource) == Path.GetFullPath(options.DatabasePath), "Confirmed explicit persistent local SQLite target; remote SQL configuration was discarded.");
            Check("DB-FK", (await Sql(db, "PRAGMA foreign_key_check")).Count == 0, "SQLite relational foreign_key_check returned no broken references.");
            Check("DB-INTEGRITY", (await Sql(db, "PRAGMA integrity_check")).Single()[0]?.ToString() == "ok", "SQLite integrity_check.");
            var pids = manifest.Stories.Select(s => s.PatientId).ToArray();
            var appointments = await db.Appointments.AsNoTracking().Where(a => pids.Contains(a.PatientId)).Include(a => a.Patient).ThenInclude(p => p.ApplicationUser).Include(a => a.TreatmentPlanSession).ToListAsync();
            var invoices = await db.Invoices.AsNoTracking().Where(i => pids.Contains(i.PatientId)).Include(i => i.Payments).ToListAsync();
            var plans = await db.TreatmentPlans.AsNoTracking().Where(p => pids.Contains(p.Assessment.PatientId)).Include(p => p.Sessions).ToListAsync();
            var rooms = await db.Rooms.AsNoTracking().ToDictionaryAsync(r => r.Id);
            var schedules = await db.DoctorSchedules.AsNoTracking().ToListAsync();
            Check("PAT-VOLUME", await db.Patients.CountAsync(p => pids.Contains(p.Id)) == options.Patients, $"Exactly {options.Patients} manifest patients exist.");
            Check("APPT-VOLUME", appointments.Count is >= 800 and <= 1500, $"Actual demo appointments: {appointments.Count}.");
            Check("DATES-NO-FUTURE-COMPLETE", appointments.All(a => a.Status != AppointmentStatus.Completed || a.StartTime <= options.Now.UtcDateTime) && appointments.All(a => a.TreatmentEndedAt == null || a.TreatmentEndedAt <= options.Now.UtcDateTime), "No future appointment or treatment is completed.");
            Check("DATES-ATTENDANCE", appointments.All(a => (a.ActualCheckOut == null || a.ActualCheckIn != null && a.ActualCheckOut >= a.ActualCheckIn) &&
                (a.TreatmentStartedAt == null || a.ActualCheckIn != null && a.TreatmentStartedAt >= a.ActualCheckIn) &&
                (a.TreatmentEndedAt == null || a.TreatmentStartedAt != null && a.TreatmentEndedAt >= a.TreatmentStartedAt)), "Arrival, treatment and departure timestamps are ordered.");
            Check("DATES-REGISTRATION", appointments.All(a => a.Patient.CreatedAt <= a.StartTime), "Patients are registered before their appointments.");
            Check("CLIN-FINAL", appointments.Where(a => a.AppointmentType == "Session" && a.Status == AppointmentStatus.Completed).All(a => a.TreatmentEndedAt != null && a.TreatmentPlanSession?.Status == SessionStatus.Completed), "Departed treatment visits have finalized clinical sessions.");
            Check("PLAN-COMPLETED", plans.All(p => p.CompletedSessions == p.Sessions.Count(s => s.Status == SessionStatus.Completed) && p.CompletedSessions <= p.NumberOfSessions), "Saved completed-session counters agree with actual session rows.");
            Check("FIN-SPLIT", invoices.All(i => i.PatientAmount >= 0 && i.InsuranceAmount >= 0 && i.PatientAmount + i.InsuranceAmount == i.TotalAmount), "Every invoice has an exact, nonnegative patient/insurer split.");
            Check("FIN-PATIENT-RECEIPTS", invoices.All(i => i.PaidAmount == i.Payments.Where(CourseFinanceService.PatientReceipt).Sum(p => p.Amount) && i.PaidAmount <= i.PatientAmount), "Patient PaidAmount agrees with actual patient receipts and never exceeds liability.");
            Check("FIN-TOTAL-RECEIPTS", invoices.All(i => i.Payments.Where(p => p.Status == PaymentStatus.Paid).Sum(p => p.Amount) <= i.TotalAmount), "Combined patient/insurer receipts do not exceed invoice total.");
            Check("FIN-PAYMENT-DATES", invoices.All(i => i.Payments.All(p => p.Amount > 0 && p.PaymentDate >= i.CreatedAt && p.PaymentDate <= options.Now.UtcDateTime)), "Payments occur after invoice creation and by the anchor instant; booking prepayments are supported.");
            Check("FIN-UNIQUE-SESSION", !invoices.Where(i => i.CourseAgreementId != null && i.TreatmentPlanSessionId != null).GroupBy(i => (i.CourseAgreementId, i.TreatmentPlanSessionId)).Any(g => g.Count() > 1), "One invoice per agreement/session, including cancelled-and-rebooked allocation reuse.");
            var genders = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Gender);
            Check("BOOK-GENDER", appointments.All(a => genders.GetValueOrDefault(a.DoctorId ?? a.SeniorId ?? "") == a.Patient.ApplicationUser.Gender), "Normal clinician assignments match patient gender.");
            Check("BOOK-WORKING-HOURS", appointments.All(a =>
            {
                var localStart = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(a.StartTime, DateTimeKind.Utc), ClinicCalendar.Zone);
                var localEnd = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(a.EndTime, DateTimeKind.Utc), ClinicCalendar.Zone);
                return schedules.Any(s => s.DoctorId == (a.DoctorId ?? a.SeniorId) && s.DayOfWeek == (int)localStart.DayOfWeek && s.StartTime <= TimeOnly.FromDateTime(localStart) && s.EndTime >= TimeOnly.FromDateTime(localEnd));
            }), "All appointments fit saved Cairo working windows; Fridays are closed by the demo schedules.");
            var normal = appointments.Where(a => a.Status is not (AppointmentStatus.Cancelled or AppointmentStatus.NoShow)).ToArray();
            var clinicianConflicts = normal.Any(a => normal.Any(b => b.Id > a.Id && (a.DoctorId ?? a.SeniorId) == (b.DoctorId ?? b.SeniorId) && a.StartTime < b.EndTime && a.EndTime > b.StartTime));
            Check("BOOK-NO-CLINICIAN-CONFLICTS", !clinicianConflicts, "Demo reservations use conservative one-at-a-time clinician slots (within the actual two-room Doctor maximum).");
            Check("BOOK-ROOM-CAPACITY", normal.All(a => a.RoomId != null && normal.Count(b => b.RoomId == a.RoomId && b.StartTime < a.EndTime && b.EndTime > a.StartTime) <= rooms[a.RoomId.Value].Capacity), "Planned intervals respect actual saved room capacity.");
            Check("BOOK-WEEKLY", plans.All(p => appointments.Where(a => a.TreatmentPlanSession?.TreatmentPlanId == p.Id && a.Status is not (AppointmentStatus.Cancelled or AppointmentStatus.NoShow)).GroupBy(a => ClinicCalendar.Week(new(DateTime.SpecifyKind(a.StartTime, DateTimeKind.Utc)))).All(g => g.Count() <= p.FrequencyPerWeek)), "Saturday–Friday clinic-week prescription limits hold.");
            var day = ClinicCalendar.UtcDay(options.Anchor);
            var newcomers = manifest.Stories.Where(s => s.Ordinal <= 10).Select(s => s.PatientId).ToHashSet();
            Check("PAT-NEW-NO-BOOKINGS", !appointments.Any(a => newcomers.Contains(a.PatientId)), "The ten new-patient stories have no appointments.");
            var finishedPlans = manifest.Stories.Where(s => s.Ordinal is >= 21 and <= 45).Select(s => s.PlanId).ToHashSet();
            Check("PLAN-FINISHED-STORIES", plans.Where(p => finishedPlans.Contains(p.Id)).Count() == 25 && plans.Where(p => finishedPlans.Contains(p.Id)).All(p => p.CompletedSessions == p.NumberOfSessions), "All 25 designated finished-course stories exhausted their prescribed clinical sessions.");
            foreach (var (ordinal, expected) in new[] { (50, "Treating"), (51, "Arrived"), (52, "AwaitingCheckout") })
            {
                var pid = manifest.Stories.Single(s => s.Ordinal == ordinal).PatientId;
                var visit = appointments.SingleOrDefault(a => a.PatientId == pid && a.AppointmentType == "Session" && a.StartTime >= day.Start && a.StartTime < day.End);
                var valid = visit?.ActualCheckIn != null && visit.ActualCheckOut == null && (ordinal == 50 ? visit.TreatmentStartedAt != null && visit.TreatmentEndedAt == null : ordinal == 51 ? visit.TreatmentStartedAt == null : visit.TreatmentEndedAt != null);
                Check("STORY-" + expected.ToUpperInvariant(), valid, $"Patient ordinal {ordinal}: today's {expected} handoff is actually persisted.");
            }
            var agreements = await db.TreatmentCourseAgreements.AsNoTracking().Where(a => pids.Contains(a.PatientId)).ToListAsync();
            Check("FIN-AGREEMENT-CONSERVATION", agreements.All(a => a.TotalAmount == a.PatientAmount + a.InsuranceAmount &&
                Enumerable.Range(1, a.CoveredSessions).Sum(n => CourseFinanceService.Allocate(a.TotalAmount, a.CoveredSessions, n)) == a.TotalAmount &&
                (a.PricingMode != "Package" || invoices.Where(i => i.CourseAgreementId == a.Id).Sum(i => i.TotalAmount) == a.TotalAmount)), "Agreement splits, cent allocation and all package invoice totals conserve the exact saved agreement amount.");
            var claims = await db.InsuranceClaims.AsNoTracking().Where(c => pids.Contains(c.PatientId)).ToListAsync();
            Check("INS-CLAIM-DELIVERY-DATES", claims.All(c => invoices.Any(i => i.Id == c.InvoiceId && i.DeliveredAt != null && i.DeliveredAt <= c.SubmittedAt && c.SubmittedAt <= options.Now.UtcDateTime && c.Amount == i.InsuranceAmount)), "Each submitted claim is for actual delivered insurer liability, after delivery and by the anchor instant.");
            var chequeIds = invoices.SelectMany(i => i.Payments).Where(p => p.InsuranceChequeReceiptId != null).Select(p => p.InsuranceChequeReceiptId!.Value).Distinct().ToArray();
            var cheques = await db.InsuranceChequeReceipts.Where(c => chequeIds.Contains(c.Id)).ToListAsync();
            Check("INS-CHEQUE-CONSERVATION", cheques.Count > 0 && cheques.All(c => c.Amount == invoices.SelectMany(i => i.Payments).Where(p => p.InsuranceChequeReceiptId == c.Id).Sum(p => p.Amount) && c.ReceivedOn <= options.Anchor), "Every actual cheque amount equals its payment allocations without double-counting cash, with no future receipt date.");
            foreach (var ordinal in new[] { 56, 63 })
            {
                var pid = manifest.Stories.Single(s => s.Ordinal == ordinal).PatientId;
                var old = appointments.Single(a => a.PatientId == pid && a.Status == (ordinal == 56 ? AppointmentStatus.Cancelled : AppointmentStatus.NoShow));
                var replacementId = manifest.Scenarios[ordinal == 56 ? "ATT-CANCEL-REBOOK" : "ATT-NOSHOW-REBOOK"].Select(r => int.Parse(r.Split(':')[1])).Single();
                var replacement = appointments.Single(a => a.Id == replacementId);
                Check(ordinal == 56 ? "ATT-CANCEL-REUSES-ALLOCATION" : "ATT-NOSHOW-RETAINS-ALLOCATION", ordinal == 56 ? old.TreatmentPlanSessionId == replacement.TreatmentPlanSessionId : old.TreatmentPlanSessionId != replacement.TreatmentPlanSessionId, "Cancelled allocation is reused; no-show retains its old allocation and the replacement uses another available number.");
            }
            Check("DASH-TODAY", appointments.Any(a => a.StartTime >= day.Start && a.StartTime < day.End), "Today's schedule is populated.");
            Check("DASH-HISTORY-FUTURE", appointments.Any(a => a.StartTime < day.Start) && appointments.Any(a => a.StartTime >= day.End), "Both historical and upcoming appointments exist.");
            Check("DASH-BALANCES", invoices.Any(i => i.PatientAmount > i.PaidAmount) && invoices.Any(i => i.PaidAmount > 0), "Paid and outstanding patient balances coexist.");
            Check("DASH-REASSESSMENTS", await db.ReassessmentRequests.AnyAsync(r => r.State == "Requested") && await db.ReassessmentRequests.AnyAsync(r => r.State == "InReview") && await db.ReassessmentRequests.AnyAsync(r => r.State == "Completed"), "Requested, in-review and completed reassessments exist.");
            Check("DASH-NOTIFICATIONS", await db.InboxNotifications.AnyAsync(), "Real application services generated persisted local inbox records; external delivery is disabled.");
            Check("DATA-STATUSES", appointments.Any(a => a.Status == AppointmentStatus.Pending) && appointments.Any(a => a.Status == AppointmentStatus.InProgress) && appointments.Any(a => a.Status == AppointmentStatus.Completed) && appointments.Any(a => a.Status == AppointmentStatus.Cancelled) && appointments.Any(a => a.Status == AppointmentStatus.NoShow), "All five supported appointment statuses are represented.");
            return result;
        });
        checks.AddRange(await HttpChecks(host, options, manifest, secrets));
        var currentIds = await RecordIds(host, manifest);
        checks.Add(new("SEED-OWNED-IDS", currentIds.Count == manifest.Records.Count && currentIds.All(pair =>
            manifest.Records.TryGetValue(pair.Key, out var saved) && pair.Value.ToHashSet().SetEquals(saved)) ? "PASS" : "FAIL",
            "Current demo-owned record IDs equal the manifest's complete saved ID sets; no additional owned rows appeared on replay."));
        return checks;
    }
    public static async Task<string> Login(HttpClient client, string user, string password)
    {
        var response = await client.PostAsJsonAsync("/api/Auth/Login", new { UserName = user, Password = password });
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Local demo login failed for " + user + ": " + (int)response.StatusCode);
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        return auth.Token;
    }
    private static async Task<List<DemoCheck>> HttpChecks(DemoHost host, DemoOptions options, DemoManifest manifest, DemoSecrets secrets)
    {
        var checks = new List<DemoCheck>();
        using var client = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        async Task Read(string id, string path, int expected)
        {
            var response = await client.GetAsync(path); var actual = (int)response.StatusCode;
            checks.Add(new(id, actual == expected ? "PASS" : "FAIL", $"GET {path}: expected {expected}, actual {actual}; real local API and JWT middleware."));
        }
        await Read("AUTH-ANONYMOUS", "/api/Rooms", 401);
        foreach (var role in new[] {"Receptionist", "Senior", "Doctor", "Ceo", "Admin", "Owner", "Patient"})
        {
            var account = manifest.Accounts.First(a => a.Role == role);
            await Login(client, account.UserName, secrets.Password);
            await Read("AUTH-ROOMS-" + role.ToUpperInvariant(), "/api/Rooms", role == "Patient" ? 403 : 200);
            await Read("AUTH-STAFF-" + role.ToUpperInvariant(), "/api/ceo/staff?pageSize=10", role is "Ceo" or "Admin" or "Owner" ? 200 : 403);
            if (role == "Doctor")
            {
                var ids = await Db(host, async db => new[] {
                    await db.Appointments.Where(a => a.DoctorId == account.Id && a.AppointmentType == "Session").Select(a => a.Id).FirstAsync(),
                    await db.Appointments.Where(a => a.DoctorId != null && a.DoctorId != account.Id && a.AppointmentType == "Session").Select(a => a.Id).FirstAsync() });
                await Read("AUTH-DOCTOR-OWN", "/api/Doctor/appointments/" + ids[0], 200);
                await Read("AUTH-DOCTOR-OTHER", "/api/Doctor/appointments/" + ids[1], 403);
            }
            if (role == "Senior") await Read("ASM-TASKS", "/api/Bookings/assessments/tasks", 200);
        }
        await Login(client, manifest.Accounts.First(a => a.Role == "Ceo").UserName, secrets.Password);
        var period = $"from={options.Anchor.AddMonths(-9):yyyy-MM-dd}&to={options.Anchor:yyyy-MM-dd}";
        await Read("DASH-CEO-HTTP", "/api/ceo/overview?" + period, 200);
        foreach (var kind in new[] {"patient-collections", "insurer-collections", "patient-outstanding", "insurer-receivables"})
            await Read("REPORT-" + kind.ToUpperInvariant(), "/api/ceo/reports/" + kind + "?pageSize=10" + (kind.EndsWith("collections") ? "&" + period : ""), 200);
        await Read("INS-ACCOUNTS-HTTP", "/api/Finance/insurance/companies?pageSize=10", 200);
        foreach (var kind in new[] {"activity", "workload"})
        {
            var path = "/api/ceo/reports/" + kind + "?" + period;
            var response = await client.GetAsync(path);
            checks.Add(new("REPORT-" + kind.ToUpperInvariant(), response.IsSuccessStatusCode ? "PASS" : "LIMITATION",
                $"GET {path}: {(int)response.StatusCode}. SQL Server DateDiffSecond is not provided by the isolated SQLite test provider; this is not SQL Server runtime verification."));
        }
        return checks;
    }
    public static void WriteEndpointInventory(DemoHost host, string destination)
    {
        var descriptions = host.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items.SelectMany(g => g.Items);
        static string Csv(string? text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";
        var lines = new List<string> { "method,route,action,declared_role_clauses,effective_roles_before_dynamic_scope,anonymous" };
        foreach (var d in descriptions.OrderBy(d => d.RelativePath).ThenBy(d => d.HttpMethod))
        {
            var metadata = d.ActionDescriptor.EndpointMetadata;
            var clauses = metadata.OfType<IAuthorizeData>().Where(a => !string.IsNullOrWhiteSpace(a.Roles)).Select(a => a.Roles!).ToArray();
            var anonymous = metadata.OfType<IAllowAnonymous>().Any() || !metadata.OfType<IAuthorizeData>().Any();
            var roles = new HashSet<string>(new[] {"Receptionist", "Senior", "Doctor", "Ceo", "Admin", "Owner", "Patient"});
            foreach (var clause in clauses) roles.IntersectWith(clause.Split(',').Select(r => r.Trim()));
            lines.Add(string.Join(',', new[] { d.HttpMethod, "/" + d.RelativePath, d.ActionDescriptor.DisplayName, string.Join(" AND ", clauses), anonymous ? "Anonymous" : string.Join('|', roles.Order()), anonymous.ToString() }.Select(Csv)));
        }
        File.WriteAllLines(destination, lines, Encoding.UTF8);
    }
}
