using Microsoft.EntityFrameworkCore;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;

namespace PTCenter.Infrastructure.Services;

public partial class BookingService
{
    private Task<bool> SeniorHasActiveVisitAsync(string senior, int excludeId) => db.Appointments.AnyAsync(a =>
        a.Id != excludeId && (a.DoctorId == senior || a.SeniorId == senior) && a.ActualCheckIn != null &&
        (a.Status == AppointmentStatus.InProgress || a.Status == AppointmentStatus.Completed) &&
        (a.AppointmentType == "Assessment"
            ? !db.Assessments.Any(s => s.AppointmentId == a.Id && s.CompletedAt != null)
            : a.Status == AppointmentStatus.InProgress && a.ActualCheckOut == null));

    private async Task<HashSet<int>> CompletedAssessmentIdsAsync(IEnumerable<Appointment> appointments)
    {
        var ids = appointments.Where(a => a.AppointmentType == "Assessment").Select(a => a.Id).ToArray();
        return (await db.Assessments.AsNoTracking().Where(a => a.AppointmentId != null && ids.Contains(a.AppointmentId.Value) && a.CompletedAt != null)
            .Select(a => a.AppointmentId!.Value).ToListAsync()).ToHashSet();
    }

    private static DateOnly AssessmentDay(DateTime start) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(start, DateTimeKind.Utc), ClinicTimeZone));

    private async Task<Dictionary<DateOnly, DateTime>> AssessmentDayEndsAsync(IEnumerable<DateTime> starts)
    {
        var dates = starts.Select(AssessmentDay).Distinct().ToArray();
        var hours = await db.DoctorSchedules.AsNoTracking().Where(s => s.Doctor.IsActive)
            .Select(s => new { s.DayOfWeek, s.EndTime }).ToListAsync();
        return dates.ToDictionary(day => day, day =>
        {
            var closing = hours.Where(s => s.DayOfWeek == (int)day.DayOfWeek).Select(s => (TimeOnly?)s.EndTime).Max();
            // Historical visits without configured hours remain pending until the Cairo calendar day has ended.
            if (closing == null) return ClinicCalendar.UtcDay(day).End;
            var local = day.ToDateTime(closing.Value, DateTimeKind.Unspecified);
            while (ClinicTimeZone.IsInvalidTime(local)) local = local.AddMinutes(1);
            var offset = ClinicTimeZone.IsAmbiguousTime(local) ? ClinicTimeZone.GetAmbiguousTimeOffsets(local).Min() : ClinicTimeZone.GetUtcOffset(local);
            return new DateTimeOffset(local, offset).UtcDateTime;
        });
    }

    public async Task<HashSet<int>> AssessmentNoShowEligibleIdsAsync(IEnumerable<int> appointmentIds)
    {
        var ids = appointmentIds.ToArray();
        if (ids.Length == 0) return [];
        var visits = await db.Appointments.AsNoTracking().Where(a => ids.Contains(a.Id) && a.AppointmentType == "Assessment" &&
            a.Status == AppointmentStatus.Pending && a.ActualCheckIn == null && a.ActualCheckOut == null &&
            a.TreatmentStartedAt == null && a.TreatmentEndedAt == null).Select(a => new { a.Id, a.StartTime }).ToListAsync();
        if (visits.Count == 0) return [];
        var ends = await AssessmentDayEndsAsync(visits.Select(a => a.StartTime));
        var now = CurrentUtc;
        return visits.Where(a => now > ends[AssessmentDay(a.StartTime)]).Select(a => a.Id).ToHashSet();
    }
}
