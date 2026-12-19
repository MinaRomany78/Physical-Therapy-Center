using Microsoft.EntityFrameworkCore;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;
using PTCenter.Infrastructure.Persistence;

namespace PTCenter.Infrastructure.Services;

internal sealed class InboxWriter(ApplicationDbContext db)
{
    internal const string FinanceAudience = "Finance";
    internal static readonly string[] FinanceRoles = ["Ceo", "Admin", "Owner"];
    private sealed class Recipient
    {
        public required string Id { get; init; }
        public required string Role { get; init; }
        public Gender Gender { get; init; }
        public DateTimeOffset? LockoutEnd { get; init; }
    }

    private IQueryable<Recipient> Employees(string? actor, string[] roles) =>
        from user in db.Users.AsNoTracking()
        join membership in db.UserRoles on user.Id equals membership.UserId
        join role in db.Roles on membership.RoleId equals role.Id
        where user.IsActive && user.Id != actor && roles.Contains(role.Name!)
        select new Recipient { Id = user.Id, Role = role.Name!, Gender = user.Gender, LockoutEnd = user.LockoutEnd };

    private async Task AddAsync(InboxKind kind, int id, string source, IQueryable<Recipient> query,
        int count = 1, decimal? amount = null, bool finance = false, CancellationToken ct = default)
    {
        var candidates = await query.ToListAsync(ct);
        if (candidates.Count == 0) return;
        var alreadySaved = (await db.InboxNotifications.Where(n => n.SourceKey == source).Select(n => n.RecipientId).ToListAsync(ct)).ToHashSet();
        var now = DateTime.UtcNow;
        foreach (var recipient in candidates.Where(r => r.LockoutEnd == null || r.LockoutEnd <= now).GroupBy(r => r.Id)
                     .Select(group => group.OrderBy(r => r.Role == "Receptionist" ? 1 : 0).ThenBy(r => r.Role).First()))
        {
            if (alreadySaved.Contains(recipient.Id)) continue;
            db.InboxNotifications.Add(new()
            {
                RecipientId = recipient.Id, Audience = finance ? FinanceAudience : recipient.Role,
                SourceKey = source, Kind = kind, ResourceId = id, ItemCount = count, Amount = amount,
                CreatedAt = now, DeliverAfter = now
            });
        }
        if (db.ChangeTracker.Entries<InboxNotification>().Any(e => e.State == EntityState.Added))
            await db.SaveChangesAsync(ct);
    }

    public Task ArrivalAsync(Appointment appointment)
    {
        var kind = appointment.AppointmentType == "Assessment" ? InboxKind.AssessmentArrived : InboxKind.TreatmentArrived;
        var assigned = appointment.SeniorId ?? appointment.DoctorId;
        var role = appointment.SeniorId != null ? "Senior" : "Doctor";
        return AddAsync(kind, appointment.Id, $"arrival:{appointment.Id}",
            Employees(db.ClinicActorId, [role]).Where(r => r.Id == assigned));
    }

    public Task AssessmentClosureAsync(int resourceId, string source, string seniorId) =>
        AddAsync(InboxKind.AssessmentClosureRequired, resourceId, source,
            Employees(null, ["Senior"]).Where(r => r.Id == seniorId));

    public Task BookingAsync(BookingBatch batch, string clinician, bool assessment, int count) =>
        AddAsync(InboxKind.AppointmentBooked, batch.Id, $"booking:{batch.Id}",
            Employees(db.ClinicActorId, [assessment ? "Senior" : "Doctor"]).Where(r => r.Id == clinician), count);

    public Task AppointmentAsync(Appointment appointment, InboxKind kind, string source, string? actor,
        string? previousDoctor = null, string? previousSenior = null)
    {
        var doctor = appointment.DoctorId;
        var senior = appointment.SeniorId;
        return AddAsync(kind, appointment.Id, source, Employees(actor ?? db.ClinicActorId, ["Receptionist", "Senior", "Doctor"])
            .Where(r => r.Role == "Receptionist" || r.Role == "Doctor" && (r.Id == doctor || r.Id == previousDoctor)
                || r.Role == "Senior" && (r.Id == senior || r.Id == previousSenior)));
    }

    public async Task PlanAsync(int patientId, int planId, string actor)
    {
        if (!await new BookingService(db).CanOpenReadyPlanAsync(patientId, planId)) return;
        await AddAsync(InboxKind.PlanReady, planId, $"plan:{planId}", Employees(actor, ["Receptionist"]));
    }

    public async Task ReviewAsync(ReassessmentRequest review, InboxKind kind, string actor)
    {
        var recipients = Employees(actor, ["Senior", "Doctor", "Receptionist"]);
        if (kind == InboxKind.ReviewRequested)
        {
            var gender = await db.Patients.Where(p => p.Id == review.PatientId).Select(p => p.ApplicationUser.Gender).SingleAsync();
            recipients = recipients.Where(r => r.Role == "Senior" && r.Gender == gender);
        }
        else
        {
            var reception = kind == InboxKind.ReviewCompleted && review.Decision is "Revise" or "Discharge";
            recipients = recipients.Where(r => r.Role == "Doctor" && r.Id == review.RequestedBy
                || r.Role == "Senior" && r.Id == review.ReviewingSeniorId || r.Role == "Receptionist" && reception);
        }
        await AddAsync(kind, review.Id, $"review:{review.Id}:{review.Version}", recipients);
    }

    public Task AbsenceAsync(DoctorAbsence absence, string actor, int count) =>
        AddAsync(InboxKind.AbsenceAttention, absence.Id, $"absence:{absence.Id}:{absence.Version}",
            Employees(actor, ["Receptionist"]), count);

    public Task InsurerAsync(InboxKind kind, int id, string actor, int count, decimal amount, CancellationToken ct = default) =>
        AddAsync(kind, id, $"finance:{kind}:{id}", Employees(actor, FinanceRoles), count, amount, finance: true, ct: ct);
}
