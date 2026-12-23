using System.Data;
using Microsoft.EntityFrameworkCore;
using PTCenter.Application.Contracts.Bookings;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;

namespace PTCenter.Infrastructure.Services;

public partial class BookingService
{
    public async Task<CheckoutReview> CheckoutReviewAsync()
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(CurrentInstant, ClinicTimeZone).DateTime);
        var end = ClinicCalendar.UtcDay(today).End;
        // All of today's visits plus overdue work. Cancelled/no-show visits require no fictitious checkout.
        var rows = await db.Appointments.AsNoTracking().Where(a => a.StartTime < end &&
            a.Status != AppointmentStatus.Cancelled && a.Status != AppointmentStatus.NoShow &&
            (a.ActualCheckOut == null || a.AppointmentType == "Assessment" && !db.Assessments.Any(s => s.AppointmentId == a.Id && s.CompletedAt != null)))
            .OrderBy(a => a.StartTime).ThenBy(a => a.Id).Select(a => new CheckoutReviewItem(a.Id, a.PatientId,
                a.Patient.ApplicationUser.FullName, a.StartTime, a.AppointmentType,
                db.Users.Where(u => u.Id == (a.DoctorId ?? a.SeniorId)).Select(u => u.FullName).FirstOrDefault(), a.Status.ToString(),
                a.ActualCheckIn == null && a.Status == AppointmentStatus.Pending ? "ResolveAttendance" :
                a.AppointmentType == "Assessment" && !db.Assessments.Any(s => s.AppointmentId == a.Id && s.CompletedAt != null) ? "SeniorSignoff" :
                a.AppointmentType == "Session" && a.TreatmentEndedAt == null ? "FinishTreatment" : "Checkout",
                a.ActualCheckIn != null && a.ActualCheckOut == null && a.Status == AppointmentStatus.InProgress && (a.AppointmentType != "Session" || a.TreatmentEndedAt != null),
                a.AppointmentType != "Assessment" && a.Status == AppointmentStatus.Pending && a.ActualCheckIn == null && a.ActualCheckOut == null && a.TreatmentStartedAt == null && a.EndTime <= CurrentUtc,
                a.AppointmentType == "Assessment" && (a.EndTime <= CurrentUtc || a.ActualCheckIn != null) && !db.Assessments.Any(s => s.AppointmentId == a.Id && s.CompletedAt != null)))
            .ToListAsync();
        var eligible = await AssessmentNoShowEligibleIdsAsync(rows.Where(r => r.AppointmentType == "Assessment").Select(r => r.AppointmentId));
        rows = rows.Select(r => r.AppointmentType == "Assessment" ? r with { CanMarkNoShow = eligible.Contains(r.AppointmentId) } : r).ToList();
        var reviewed = await db.ReceptionDayReviews.AsNoTracking().Where(r => r.ClinicDate == today).Select(r => (DateTime?)r.ReviewedAt).SingleOrDefaultAsync();
        return new(today, rows, reviewed);
    }

    public async Task<CheckoutReview> CompleteCheckoutReviewAsync(string actor)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await ClinicMutationLock.AcquireAsync(db);
        var review = await CheckoutReviewAsync();
        if (!review.CanCloseDay) throw Rule("CheckoutReviewRequired",
            "Resolve all appointments and outstanding clinical work before completing the daily checkout review.", 409, review);
        var saved = await db.ReceptionDayReviews.SingleOrDefaultAsync(r => r.ClinicDate == review.Date);
        if (saved == null) db.ReceptionDayReviews.Add(new ReceptionDayReview { ClinicDate = review.Date, ReviewedAt = CurrentUtc, ReviewedBy = actor });
        else { saved.ReviewedAt = CurrentUtc; saved.ReviewedBy = actor; }
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return review with { ReviewedAt = CurrentUtc };
    }
}
