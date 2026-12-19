using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PTCenter.Domain.Entities;
using PTCenter.Infrastructure.Persistence;
using PTCenter.Infrastructure.Services;

namespace PTCenter.Api.Controllers;

public sealed record InboxVisit(int AppointmentId, int PatientId, string PatientName, string Kind, string State, DateTime StartsAt);
public sealed record InboxTarget(string Type, int? PatientId = null, int? PlanId = null, int? ReviewId = null,
    InboxVisit[]? Visits = null, string? State = null, int? CompanyId = null, string[]? Months = null,
    int? ReceiptId = null, string? Reference = null, decimal? Amount = null, string? Decision = null, int? AssessmentId = null);

public sealed class NotificationTargets(ApplicationDbContext db, BookingService bookings, ReassessmentService reviews)
{
    public async Task<InboxTarget?> ResolveAsync(InboxNotification item, CancellationToken ct)
    {
        var id = item.ResourceId;
        var actor = item.RecipientId;
        switch (item.Kind)
        {
            case InboxKind.AssessmentClosureRequired:
                if (item.SourceKey.StartsWith(BookingService.AssessmentReminderPrefix + "assessment:", StringComparison.Ordinal))
                {
                    var assessment = await db.Assessments.AsNoTracking().Where(a => a.Id == id && a.SeniorId == actor)
                        .Select(a => new { a.Id, a.PatientId }).SingleOrDefaultAsync(ct);
                    return assessment is null ? null : new("assessment", PatientId: assessment.PatientId, AssessmentId: assessment.Id);
                }
                var assessmentVisits = await Visits(AuthorizedVisits(item).Where(a => a.Id == id && a.AppointmentType == "Assessment"), ct);
                return assessmentVisits.Length == 0 ? null : new("appointments", Visits: assessmentVisits);
            case InboxKind.PlanReady:
                var patient = await db.TreatmentPlans.Where(p => p.Id == id)
                    .Select(p => (int?)p.Assessment.PatientId).SingleOrDefaultAsync(ct);
                if (patient is not int patientId) return null;
                return new("booking", PatientId: patientId, PlanId: id,
                    State: await bookings.CanOpenReadyPlanAsync(patientId, id) ? "Bookable" : "Unavailable");
            case InboxKind.ReviewRequested:
            case InboxKind.ReviewCompleted:
            case InboxKind.ReviewCancelled:
                var review = await reviews.VisibleRequests(actor, item.Audience == "Receptionist", item.Audience == "Senior")
                    .Where(r => r.Id == id).Select(r => new { r.RelatedAppointmentId, r.State, r.Decision }).SingleOrDefaultAsync(ct);
                if (review is null) return null;
                var visit = review.RelatedAppointmentId is int related
                    ? await Visits(AuthorizedVisits(item).Where(a => a.Id == related), ct) : [];
                return new("review", ReviewId: id, Visits: visit, State: review.State, Decision: review.Decision);
            case InboxKind.AbsenceAttention:
                if (!await db.DoctorAbsences.AnyAsync(a => a.Id == id, ct)) return null;
                var affected = (await bookings.AffectedBookingsAsync()).Where(a => a.AbsenceIds.Contains(id)).Select(a => a.AppointmentId).ToArray();
                return new("absence", Visits: await Visits(AuthorizedVisits(item).Where(a => affected.Contains(a.Id)), ct),
                    State: affected.Length == 0 ? "Resolved" : "NeedsAttention");
            case InboxKind.ClaimsSubmitted:
                var submission = await db.InsuranceClaimSubmissions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
                return submission is null ? null : new("insurance", CompanyId: submission.InsuranceCompanyId,
                    Months: [Month(submission.ServiceMonth)], Reference: submission.Reference, Amount: item.Amount);
            case InboxKind.ClaimSubmitted:
            case InboxKind.InsurerSettlement:
                var claimId = item.Kind == InboxKind.ClaimSubmitted ? id : await db.Payments.Where(p => p.Id == id)
                    .Select(p => p.InsuranceClaimId ?? 0).SingleOrDefaultAsync(ct);
                var claim = await db.InsuranceClaims.AsNoTracking().SingleOrDefaultAsync(c => c.Id == claimId, ct);
                if (claim is null) return null;
                var delivered = await db.Invoices.Where(i => i.Id == claim.InvoiceId).Select(i => i.DeliveredAt).SingleOrDefaultAsync(ct);
                return new("insurance", CompanyId: claim.InsuranceCompanyId, Reference: claim.SubmissionReference, Amount: item.Amount,
                    Months: delivered is DateTime date ? [Month(DateOnly.FromDateTime(
                        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(date, DateTimeKind.Utc), ClinicCalendar.Zone)))] : []);
            case InboxKind.ChequeRecorded:
                var cheque = await db.InsuranceChequeReceipts.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
                if (cheque is null) return null;
                var months = await db.Payments.Where(p => p.InsuranceChequeReceiptId == id && p.InsuranceServiceMonth != null)
                    .Select(p => p.InsuranceServiceMonth!.Value).Distinct().OrderBy(m => m).ToListAsync(ct);
                return new("insurance", CompanyId: cheque.InsuranceCompanyId, Months: months.Select(Month).ToArray(),
                    ReceiptId: id, Reference: cheque.ChequeNumber, Amount: cheque.Amount);
            default:
                var appointments = AuthorizedVisits(item);
                appointments = item.Kind == InboxKind.AppointmentBooked
                    ? appointments.Where(a => a.BookingBatchId == id) : appointments.Where(a => a.Id == id);
                var visits = await Visits(appointments, ct);
                return visits.Length == 0 ? null : new("appointments", Visits: visits);
        }
    }

    private IQueryable<Appointment> AuthorizedVisits(InboxNotification item) => item.Audience switch
    {
        "Receptionist" => db.Appointments,
        "Senior" => db.Appointments.Where(a => a.SeniorId == item.RecipientId),
        "Doctor" => db.Appointments.Where(a => a.DoctorId == item.RecipientId),
        _ => db.Appointments.Where(_ => false)
    };

    private static async Task<InboxVisit[]> Visits(IQueryable<Appointment> appointments, CancellationToken ct)
    {
        var rows = await appointments.AsNoTracking().OrderBy(a => a.StartTime).ThenBy(a => a.Id)
            .Select(a => new { Appointment = a, a.Patient.ApplicationUser.FullName }).ToListAsync(ct);
        return rows.Select(row => new InboxVisit(row.Appointment.Id, row.Appointment.PatientId, row.FullName,
            row.Appointment.AppointmentType, DoctorWorkspaceService.State(row.Appointment), row.Appointment.StartTime)).ToArray();
    }

    private static string Month(DateOnly day) => day.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}
