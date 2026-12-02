using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using PTCenter.Domain.Entities;

namespace PTCenter.Infrastructure.Persistence;

public sealed record ClinicWrite(string Kind, int? Id, int? PatientId, int? RelatedId, string? ClinicianId, string? PreviousClinicianId);
public sealed record CommittedClinicChanges(Guid? OperationId, IReadOnlyList<ClinicWrite> Writes);

public interface ICommittedClinicChangeSink
{
    void Enqueue(CommittedClinicChanges changes);
}

public sealed class ClinicSaveObserver(ICommittedClinicChangeSink sink, ClinicTransactionObserver transactions,
    Microsoft.AspNetCore.Http.IHttpContextAccessor request) : SaveChangesInterceptor
{
    private sealed record Pending(Guid? OperationId, Func<ClinicWrite>[] ReadWrites);
    private readonly ConditionalWeakTable<DbContext, Pending> pending = new();

    private void Capture(DbContext? db)
    {
        if (db is null) return;
        var writes = db.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(CaptureWrite).OfType<Func<ClinicWrite>>().ToArray();
        pending.Remove(db);
        if (writes.Length == 0) return;
        var header = request.HttpContext?.Request.Headers["X-Clinic-Operation"].ToString();
        pending.Add(db, new(Guid.TryParseExact(header, "D", out var id) ? id : null, writes));
    }

    private static Func<ClinicWrite>? CaptureWrite(EntityEntry entry)
    {
        bool Changed(string property) => entry.State != EntityState.Modified || entry.Property(property).IsModified;
        string? Previous(string property) => entry.State != EntityState.Added
            ? entry.Property(property).OriginalValue as string : null;
        return entry.Entity switch
        {
            Patient patient => () => new("patients", patient.Id, patient.Id, null, null, null),
            InsuranceDetails => () => new("patients", null,
                (int?)entry.Property(entry.Metadata.FindOwnership()!.Properties.Single().Name).CurrentValue, null, null, null),
            InsuranceDocument document => () => new("documents", document.Id, document.PatientId, null, null, null),
            Assessment assessment when assessment.CompletedAt is not null => () => new("signedAssessments", assessment.Id, assessment.PatientId, assessment.AppointmentId, assessment.SeniorId, null),
            Assessment assessment => () => new("assessments", assessment.Id, assessment.PatientId, assessment.AppointmentId, assessment.SeniorId, null),
            TreatmentPlan plan => PlanWrite(plan, Previous(nameof(TreatmentPlan.DoctorId))),
            Appointment appointment => AppointmentWrite(appointment, Previous(nameof(Appointment.DoctorId)) ?? Previous(nameof(Appointment.SeniorId))),
            TreatmentPlanSession session when Changed(nameof(TreatmentPlanSession.Status)) || Changed(nameof(TreatmentPlanSession.SessionDate))
                || Changed(nameof(TreatmentPlanSession.CheckIn)) || Changed(nameof(TreatmentPlanSession.CheckOut))
                || Changed(nameof(TreatmentPlanSession.PaymentStatus)) => () => new("sessions", session.Id, null, session.TreatmentPlanId, null, null),
            TreatmentPlanSession session => () => new("sessionNotes", session.Id, null, session.TreatmentPlanId, null, null),
            TreatmentSessionRecord note => () => new("notes", note.AppointmentId, null, note.AppointmentId, null, null),
            SessionNote note => () => new("notes", note.Id, null, note.AppointmentId, null, null),
            ReassessmentRequest review => ReviewWrite(review, Previous(nameof(ReassessmentRequest.State)) == "Requested"),
            ReAssessment review => () => new("legacyReassessments", review.Id, null, review.TreatmentPlanId, null, null),
            DoctorAbsence absence => () => new("absences", absence.Id, null, null, absence.DoctorId, null),
            AppointmentScheduleChange change => () => new("coverage", change.Id, change.PatientId, change.AppointmentId, null, null),
            Invoice invoice => () => new("billing", invoice.Id, invoice.PatientId, invoice.AppointmentId, null, null),
            Payment payment => () => new("payments", payment.Id, null, payment.InvoiceId, null, null),
            TreatmentCourseAgreement agreement => () => new("billing", agreement.Id, agreement.PatientId, null, null, null),
            InsuranceClaim claim => () => new("claims", claim.Id, claim.PatientId, null, null, null),
            InsuranceClaimSubmission or InsuranceChequeReceipt => () => new("claims", null, null, null, null, null),
            ApplicationUser user when entry.State != EntityState.Modified || new[] { nameof(ApplicationUser.IsActive), nameof(ApplicationUser.FullName),
                nameof(ApplicationUser.UserName), nameof(ApplicationUser.PhoneNumber), nameof(ApplicationUser.Email),
                nameof(ApplicationUser.BirthDate), nameof(ApplicationUser.Gender) }.Any(property =>
                    Changed(property) && !Equals(entry.Property(property).OriginalValue, entry.Property(property).CurrentValue))
                => () => new("identity", null, null, null, user.Id, null),
            Microsoft.AspNetCore.Identity.IdentityUserRole<string> => () => new("staff", null, null, null, null, null),
            DoctorSchedule => () => new("staff", null, null, null, null, null),
            Room => () => new("rooms", null, null, null, null, null),
            InsuranceCompany => () => new("companies", null, null, null, null, null),
            ClinicSettings => () => new("settings", null, null, null, null, null),
            _ => null
        };
    }

    private static Func<ClinicWrite> PlanWrite(TreatmentPlan plan, string? previousDoctor) =>
        () => new("plans", plan.Id, null, plan.AssessmentId, plan.DoctorId, previousDoctor);

    private static Func<ClinicWrite> AppointmentWrite(Appointment appointment, string? previousDoctor) =>
        () => new("appointments", appointment.Id, appointment.PatientId, appointment.TreatmentPlanSessionId,
            appointment.DoctorId ?? appointment.SeniorId, previousDoctor);

    private static Func<ClinicWrite> ReviewWrite(ReassessmentRequest review, bool wasRequested) =>
        () => new(wasRequested || review.State == "Requested" ? "requestedReviews" : "reassessments",
            review.Id, review.PatientId, review.TreatmentPlanId, review.RequestedBy, review.ReviewingSeniorId);

    private void Saved(DbContext? db, int result)
    {
        if (db is null || !pending.TryGetValue(db, out var save)) return;
        pending.Remove(db);
        if (result == 0) return;
        var changes = new CommittedClinicChanges(save.OperationId, save.ReadWrites.Select(read => read()).ToArray());
        if (db.Database.CurrentTransaction is { } transaction)
            transactions.Stage(transaction.GetDbTransaction(), changes);
        else
            sink.Enqueue(changes);
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData data, InterceptionResult<int> result)
    { Capture(data.Context); return result; }
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data, InterceptionResult<int> result, CancellationToken ct = default)
    { Capture(data.Context); return ValueTask.FromResult(result); }
    public override int SavedChanges(SaveChangesCompletedEventData data, int result)
    { Saved(data.Context, result); return result; }
    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data, int result, CancellationToken ct = default)
    { Saved(data.Context, result); return ValueTask.FromResult(result); }
    public override void SaveChangesFailed(DbContextErrorEventData data)
    { if (data.Context is { } db) pending.Remove(db); }
    public override Task SaveChangesFailedAsync(DbContextErrorEventData data, CancellationToken ct = default)
    { SaveChangesFailed(data); return Task.CompletedTask; }
    public override void SaveChangesCanceled(DbContextEventData data)
    { if (data.Context is { } db) pending.Remove(db); }
    public override Task SaveChangesCanceledAsync(DbContextEventData data, CancellationToken ct = default)
    { SaveChangesCanceled(data); return Task.CompletedTask; }
}

public sealed class ClinicTransactionObserver(ICommittedClinicChangeSink sink) : DbTransactionInterceptor
{
    private readonly ConditionalWeakTable<DbTransaction, List<CommittedClinicChanges>> pending = new();

    internal void Stage(DbTransaction transaction, CommittedClinicChanges changes) => pending.GetOrCreateValue(transaction).Add(changes);

    private void Commit(DbTransaction transaction)
    {
        if (!pending.TryGetValue(transaction, out var changes)) return;
        pending.Remove(transaction);
        foreach (var operation in changes.GroupBy(change => change.OperationId))
            sink.Enqueue(new(operation.Key, operation.SelectMany(change => change.Writes).Distinct().ToArray()));
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData data) => Commit(transaction);
    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData data, CancellationToken ct = default)
    { Commit(transaction); return Task.CompletedTask; }
    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData data) => pending.Remove(transaction);
    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData data, CancellationToken ct = default)
    { pending.Remove(transaction); return Task.CompletedTask; }
    public override void TransactionFailed(DbTransaction transaction, TransactionErrorEventData data) => pending.Remove(transaction);
    public override Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData data, CancellationToken ct = default)
    { pending.Remove(transaction); return Task.CompletedTask; }
}
