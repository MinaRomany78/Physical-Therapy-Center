using Microsoft.EntityFrameworkCore;
using PTCenter.Domain.Entities.Enums;
using PTCenter.Infrastructure.Persistence;

namespace PTCenter.Api.Realtime;

internal sealed class ClinicInvalidationScope
{
    private sealed record Plan(int Id, int PatientId, string DoctorId);
    private sealed record Visit(int Id, int PatientId, string? DoctorId, string? SeniorId, int? PlanId);
    private readonly List<(ClinicWrite Write, int? PatientId, Visit? Visit)> changes = [];
    private Dictionary<int, Gender> patientGenders = [];
    private List<Plan> plans = [];
    private List<Visit> visits = [];

    public static async Task<ClinicInvalidationScope> Create(ApplicationDbContext db, IReadOnlyList<ClinicWrite> writes, CancellationToken ct)
    {
        var scope = new ClinicInvalidationScope();
        var notes = Ids(writes, "notes");
        var planIds = Ids(writes, "sessions", "sessionNotes", "legacyReassessments", "reassessments", "requestedReviews");
        var invoiceIds = Ids(writes, "payments");
        var assessmentIds = Ids(writes, "plans");
        var changedUsers = writes.Where(write => write.Kind == "identity").Select(write => write.ClinicianId!).Distinct().ToArray();
        var linkedPatients = changedUsers.Length == 0 ? [] : await db.Patients.IgnoreQueryFilters()
            .Where(p => changedUsers.Contains(p.ApplicationUserId)).Select(p => new { p.ApplicationUserId, p.Id }).ToListAsync(ct);
        var staffUsers = changedUsers.Length == 0 ? [] : await (from userRole in db.UserRoles
            join role in db.Roles on userRole.RoleId equals role.Id
            where changedUsers.Contains(userRole.UserId) && role.Name != "Patient"
            select userRole.UserId).Distinct().ToListAsync(ct);
        var assessments = assessmentIds.Length == 0 ? [] : await db.Assessments.IgnoreQueryFilters()
            .Where(a => assessmentIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.PatientId, ct);
        var linkedVisits = notes.Length == 0 ? [] : await Visits(db.Appointments.IgnoreQueryFilters().Where(a => notes.Contains(a.Id))).ToDictionaryAsync(a => a.Id, ct);
        var linkedPlans = planIds.Length == 0 ? [] : await db.TreatmentPlans.IgnoreQueryFilters()
            .Where(p => planIds.Contains(p.Id)).Select(p => new { p.Id, p.Assessment.PatientId })
            .ToDictionaryAsync(p => p.Id, p => p.PatientId, ct);
        var invoices = invoiceIds.Length == 0 ? [] : await db.Invoices.IgnoreQueryFilters()
            .Where(i => invoiceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.PatientId, ct);
        foreach (var write in writes)
        {
            if (write.Kind == "identity")
            {
                foreach (var patientRow in linkedPatients.Where(row => row.ApplicationUserId == write.ClinicianId))
                    scope.changes.Add((write with { Kind = "patients" }, patientRow.Id, null));
                if (staffUsers.Contains(write.ClinicianId!))
                    scope.changes.Add((write with { Kind = "staff" }, null, null));
                continue;
            }
            var related = write.RelatedId.GetValueOrDefault();
            var visit = write.Kind == "notes" ? linkedVisits.GetValueOrDefault(related) : null;
            var patient = write.PatientId ?? (write.Kind switch
            {
                "plans" => Positive(assessments.GetValueOrDefault(related)),
                "sessions" or "sessionNotes" or "legacyReassessments" => Positive(linkedPlans.GetValueOrDefault(related)),
                "payments" => Positive(invoices.GetValueOrDefault(related)),
                "notes" => visit?.PatientId,
                _ => null
            });
            scope.changes.Add((write, patient, visit));
        }

        var patients = scope.changes.Select(change => change.PatientId).OfType<int>().Distinct().ToArray();
        if (patients.Length == 0) return scope;
        scope.plans = await db.TreatmentPlans.Where(p => patients.Contains(p.Assessment.PatientId))
            .Select(p => new Plan(p.Id, p.Assessment.PatientId, p.DoctorId)).ToListAsync(ct);
        scope.visits = await Visits(db.Appointments.Where(a => patients.Contains(a.PatientId))).ToListAsync(ct);
        if (writes.Any(w => w.Kind == "requestedReviews"))
            scope.patientGenders = await db.Patients.Where(p => patients.Contains(p.Id))
                .Select(p => new { p.Id, p.ApplicationUser.Gender }).ToDictionaryAsync(p => p.Id, p => p.Gender, ct);
        return scope;
    }

    private static int[] Ids(IEnumerable<ClinicWrite> writes, params string[] kinds) =>
        writes.Where(write => kinds.Contains(write.Kind)).Select(write => write.RelatedId).OfType<int>().Distinct().ToArray();
    private static int? Positive(int id) => id > 0 ? id : null;
    private static IQueryable<Visit> Visits(IQueryable<Domain.Entities.Appointment> visits) =>
        visits.Select(a => new Visit(a.Id, a.PatientId, a.DoctorId, a.SeniorId,
            a.TreatmentPlanSession == null ? null : a.TreatmentPlanSession.TreatmentPlanId));

    public ResourceInvalidation[] For(ClinicConnection connection, Gender gender)
    {
        var id = connection.UserId;
        var management = connection.Roles.Overlaps(["Ceo", "Admin", "Owner"]);
        var operations = management || connection.Roles.Contains("Receptionist");
        var senior = connection.Roles.Contains("Senior");
        var doctor = connection.Roles.Contains("Doctor");
        var resources = new Dictionary<string, HashSet<int>?>();
        void Add(string resource, int? patient = null)
        {
            if (!resources.TryGetValue(resource, out var patients)) resources[resource] = patients = [];
            if (patient is int key) patients?.Add(key);
            else resources[resource] = null;
        }

        foreach (var (write, patient, visit) in changes)
        {
            var assignedVisit = (doctor || senior) && patient is not null &&
                visits.Any(a => a.PatientId == patient && (a.DoctorId == id || a.SeniorId == id));
            var assignedPatient = doctor && patient is not null &&
                (assignedVisit || plans.Any(p => p.PatientId == patient && p.DoctorId == id));
            switch (write.Kind)
            {
                case "appointments":
                    if (operations || senior) Add("appointments", patient);
                    else if (doctor && write.ClinicianId == id) Add("appointments", patient);
                    else if (doctor && write.PreviousClinicianId == id) Add("appointments");
                    if (operations || senior || write.ClinicianId == id || write.PreviousClinicianId == id) Add("capacity");
                    break;
                case "sessions":
                    if (operations || senior || assignedPatient) Add("sessions", patient);
                    if (operations) Add("billing", patient);
                    if (operations || senior || assignedPatient) Add("capacity");
                    break;
                case "plans":
                case "signedAssessments":
                    if (operations) Add("booking", patient);
                    if (management || senior || assignedPatient) Add("clinical", patient);
                    if (doctor && write.PreviousClinicianId == id && !assignedPatient) Add("clinical");
                    break;
                case "assessments":
                    if (management || senior && write.ClinicianId == id) Add("clinical", patient);
                    break;
                case "notes":
                case "sessionNotes":
                case "legacyReassessments":
                    if (management || senior && (visit is null || visit.SeniorId == id) ||
                        doctor && (visit is null ? assignedPatient : visit.DoctorId == id))
                        Add("clinical", patient);
                    break;
                case "reassessments":
                case "requestedReviews":
                    var seniorScope = senior && (write.PreviousClinicianId == id ||
                        write.Kind == "requestedReviews" && patient is int patientId &&
                        patientGenders.TryGetValue(patientId, out var patientGender) && patientGender == gender);
                    var doctorScope = doctor && (write.ClinicianId == id ||
                        plans.Any(p => p.Id == write.RelatedId && p.DoctorId == id) ||
                        visits.Any(a => a.PlanId == write.RelatedId && a.DoctorId == id));
                    if (operations || seniorScope || doctorScope) Add("reassessments", patient);
                    break;
                case "patients":
                case "documents":
                    if (operations || senior || assignedPatient) Add(write.Kind, patient);
                    break;
                case "billing":
                case "payments":
                    if (operations) Add("billing", patient);
                    if (assignedVisit) Add("paymentGate", patient);
                    break;
                case "claims":
                    if (operations) Add("insuranceFinance", patient);
                    break;
                case "coverage":
                    if (operations || senior) Add("absences", patient);
                    break;
                case "absences":
                    if (operations || senior || write.ClinicianId == id) {
                        Add("absences");
                        Add("capacity");
                    }
                    break;
                case "staff":
                case "rooms":
                case "companies":
                case "settings":
                    Add(write.Kind);
                    break;
            }
        }

        return resources.Select(value => new ResourceInvalidation(value.Key, value.Value?.Order().ToArray())).ToArray();
    }
}
