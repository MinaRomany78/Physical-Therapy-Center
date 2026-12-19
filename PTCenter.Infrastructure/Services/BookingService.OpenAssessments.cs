using System.Data;
using Microsoft.EntityFrameworkCore;
using PTCenter.Application.Contracts.Bookings;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;

namespace PTCenter.Infrastructure.Services;

public partial class BookingService
{
    public const string AssessmentReminderPrefix = "AssessmentClosureRequired:";

    private async Task<List<OpenAssessment>> OpenAssessmentsAsync(int patientId)
    {
        var visits = await db.Appointments.AsNoTracking().Where(a => a.PatientId == patientId && a.AppointmentType == "Assessment" &&
            a.Status != AppointmentStatus.Cancelled && a.Status != AppointmentStatus.NoShow &&
            !db.Assessments.Any(s => s.AppointmentId == a.Id && s.CompletedAt != null))
            .OrderBy(a => a.StartTime).Select(a => new {
                a.Id, a.StartTime, a.EndTime, a.SeniorId, a.Status, a.ActualCheckIn, a.ActualCheckOut,
                SeniorName = db.Users.Where(u => u.Id == a.SeniorId).Select(u => u.FullName).FirstOrDefault(),
                AssessmentId = db.Assessments.Where(s => s.AppointmentId == a.Id).Select(s => (int?)s.Id).FirstOrDefault()
            }).ToListAsync();
        // Include legacy drafts without an appointment so they cannot bypass the clinical signoff requirement.
        var drafts = await db.Assessments.AsNoTracking().Where(a => a.PatientId == patientId && a.CompletedAt == null && a.AppointmentId == null)
            .Select(a => new { a.Id, a.AssessmentDate, a.SeniorId, SeniorName = a.Senior.FullName }).ToListAsync();
        var keys = visits.Select(a => AssessmentReminderPrefix + "appointment:" + a.Id)
            .Concat(drafts.Select(a => AssessmentReminderPrefix + "assessment:" + a.Id)).ToList();
        var sent = await db.InboxNotifications.AsNoTracking().Where(n => n.Kind == InboxKind.AssessmentClosureRequired && n.Audience == "Senior" && keys.Contains(n.SourceKey))
            .Select(n => new { n.SourceKey, n.RecipientId }).ToListAsync();
        var result = visits.Select(a => new OpenAssessment(a.Id, a.AssessmentId, a.StartTime, a.SeniorId, a.SeniorName,
            a.Status.ToString(), a.ActualCheckIn != null && a.ActualCheckOut == null,
            a.EndTime <= CurrentUtc || a.ActualCheckIn != null || a.Status == AppointmentStatus.Completed,
            sent.Any(n => n.SourceKey == AssessmentReminderPrefix + "appointment:" + a.Id && n.RecipientId == a.SeniorId))).ToList();
        result.AddRange(drafts.Select(a => new OpenAssessment(null, a.Id, a.AssessmentDate, a.SeniorId, a.SeniorName,
            "Unsigned", false, true, sent.Any(n => n.SourceKey == AssessmentReminderPrefix + "assessment:" + a.Id && n.RecipientId == a.SeniorId))));
        return result.OrderBy(a => a.StartTime).ToList();
    }

    private async Task QueueAssessmentFollowUpAsync(int patientId)
    {
        foreach (var open in await OpenAssessmentsAsync(patientId))
        {
            if (!open.RequiresSeniorResponse || open.NotificationSent || string.IsNullOrEmpty(open.SeniorId)) continue;
            var source = AssessmentReminderPrefix + (open.AppointmentId is int visit ? "appointment:" + visit : "assessment:" + open.AssessmentId);
            await new InboxWriter(db).AssessmentClosureAsync(open.AppointmentId ?? open.AssessmentId!.Value, source, open.SeniorId);
        }
    }

    public async Task<List<OpenAssessment>> FollowUpAssessmentAsync(int patientId)
    {
        await PatientAsync(patientId);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await ClinicMutationLock.AcquireAsync(db);
        await QueueAssessmentFollowUpAsync(patientId);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return await OpenAssessmentsAsync(patientId);
    }
}
