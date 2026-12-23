using Microsoft.EntityFrameworkCore;
using PTCenter.Application.Contracts.Bookings;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;
using PTCenter.Infrastructure.Services;
using Xunit;

namespace PTCenter.Tests;

public sealed partial class BookingDatabaseTests
{
    private async Task<BookingRequest> QueuedAssessmentAsync(DateTimeOffset? arrival = null)
    {
        var key = Guid.NewGuid().ToString("N");
        var patient = new Patient { ApplicationUser = new ApplicationUser { Id = key, UserName = key, FullName = "Queued patient", Gender = Gender.Male }, PaymentType = "Cash" };
        db.Patients.Add(patient); await db.SaveChangesAsync();
        return new() { IdempotencyKey = key, PatientId = patient.Id, ClinicianId = "senior", RoomId = 1, StartsAt = [arrival ?? start], AssessmentCharge = "Free" };
    }

    private Task<BookingPlan> SignQueuedAssessmentAsync(int id) => service.CompleteAssessmentAsync(new() {
        AppointmentId = id, Diagnosis = "Saved diagnosis", DoctorId = "doctor", NumberOfSessions = 4, FrequencyPerWeek = 2, TreatmentType = "Physio"
    }, "senior", false);

    [Fact]
    public async Task Assessment_arrival_queue_accepts_identical_and_nearby_times_without_reserving_rooms_or_seniors()
    {
        foreach (var arrival in new[] { start, start, start.AddMinutes(5) })
        {
            var request = await QueuedAssessmentAsync(arrival);
            var preview = await service.PreviewAsync(request);
            Assert.True(preview.CanSave);
            Assert.Equal("ApproximateArrival", Assert.Single(preview.Appointments).TimingMode);
            Assert.Equal(arrival, preview.Appointments[0].EndTime);
            var receipt = await service.CreateAsync(request);
            Assert.Equal("ApproximateArrival", receipt.Appointments[0].TimingMode);
            Assert.Equal(arrival, receipt.Appointments[0].EndTime);
        }
        Assert.Equal(3, await db.Appointments.CountAsync());
        var room = (await new RoomService(db).GetByIdAsync(1)).Value;
        Assert.Equal(0, room.CurrentLoad); Assert.Empty(room.Occupants);
        var next = await QueuedAssessmentAsync();
        Assert.Equal(0, Assert.Single(await service.CliniciansAsync(next.PatientId, null)).CurrentLoad);
        Assert.Single((await new RoomService(db).GetAvailableAsync(new() { StartsAt = [start] })).Value);
        var firstPatient = await db.Appointments.Select(a => a.PatientId).FirstAsync();
        next.PatientId = firstPatient;
        Assert.Contains("AssessmentAlreadyBooked", (await service.PreviewAsync(next)).Errors);
    }

    [Fact]
    public async Task Assessment_signoff_releases_senior_but_physical_capacity_requires_checkout()
    {
        var first = await service.CreateAsync(await QueuedAssessmentAsync());
        var second = await service.CreateAsync(await QueuedAssessmentAsync());
        var firstId = first.Appointments.Single().Id; var secondId = second.Appointments.Single().Id;
        await ArriveForTest(firstId);
        Assert.Equal("Booking.ActualOccupancy", (await Assert.ThrowsAsync<BookingRuleException>(() => ArriveForTest(secondId))).Code);
        await SignQueuedAssessmentAsync(firstId);
        var secondPatient = (await db.Appointments.FindAsync(secondId))!.PatientId;
        Assert.Equal(0, Assert.Single(await service.CliniciansAsync(secondPatient, null)).CurrentLoad);
        Assert.Equal(1, (await new RoomService(db).GetByIdAsync(1)).Value.CurrentLoad);
        Assert.Null((await db.Appointments.FindAsync(firstId))!.ActualCheckOut);
        Assert.Equal("Booking.ActualOccupancy", (await Assert.ThrowsAsync<BookingRuleException>(() => ArriveForTest(secondId))).Code);
        await service.TransitionAsync(firstId, AppointmentStatus.Completed);
        await ArriveForTest(secondId);
        Assert.Equal(1, (await new RoomService(db).GetByIdAsync(1)).Value.CurrentLoad);
    }

    [Fact]
    public async Task Signed_assessment_allows_next_patient_before_checkout_when_room_has_spare_capacity()
    {
        (await db.Rooms.FindAsync(1))!.Capacity = 2; await db.SaveChangesAsync();
        var first = await service.CreateAsync(await QueuedAssessmentAsync());
        var second = await service.CreateAsync(await QueuedAssessmentAsync());
        await ArriveForTest(first.Appointments[0].Id);
        Assert.Equal("Booking.ActualOccupancy", (await Assert.ThrowsAsync<BookingRuleException>(() => ArriveForTest(second.Appointments[0].Id))).Code);
        await SignQueuedAssessmentAsync(first.Appointments[0].Id);
        await ArriveForTest(second.Appointments[0].Id);
        Assert.Equal(2, (await new RoomService(db).GetByIdAsync(1)).Value.CurrentLoad);
        Assert.Null((await db.Appointments.FindAsync(first.Appointments[0].Id))!.ActualCheckOut);
    }

    [Fact]
    public async Task Departure_does_not_sign_an_assessment_or_release_its_senior_and_existing_signoff_does()
    {
        var first = await service.CreateAsync(await QueuedAssessmentAsync());
        var next = await QueuedAssessmentAsync();
        var second = await service.CreateAsync(next);
        await ArriveForTest(first.Appointments[0].Id);
        await service.SaveAssessmentDraftAsync(new() { AppointmentId = first.Appointments[0].Id, Diagnosis = "Draft diagnosis" }, "senior", false);
        await service.TransitionAsync(first.Appointments[0].Id, AppointmentStatus.Completed);
        Assert.Equal(0, (await new RoomService(db).GetByIdAsync(1)).Value.CurrentLoad);
        Assert.Equal(1, Assert.Single(await service.CliniciansAsync(next.PatientId, null)).CurrentLoad);
        Assert.Equal("Booking.ActualOccupancy", (await Assert.ThrowsAsync<BookingRuleException>(() => ArriveForTest(second.Appointments[0].Id))).Code);
        var assessment = await db.Assessments.SingleAsync(a => a.AppointmentId == first.Appointments[0].Id);
        await service.CompleteExistingAssessmentAsync(assessment.Id, "senior", false);
        Assert.Equal(clinicClock.Now.UtcDateTime, assessment.CompletedAt);
        await ArriveForTest(second.Appointments[0].Id);
    }

    [Fact]
    public async Task Assessment_no_show_uses_clinic_day_close_and_server_clock_without_automatic_processing()
    {
        // The Senior finishes at 20:00, but the clinic remains open until the Doctor finishes at 22:00 Cairo.
        foreach (var hours in await db.DoctorSchedules.Where(s => s.DoctorId == "doctor").ToListAsync()) hours.EndTime = new(22, 0);
        await db.SaveChangesAsync();
        var request = await QueuedAssessmentAsync(); request.AssessmentCharge = "Paid"; request.UnitPrice = 100; request.Deposit = 20; request.PaymentMethod = PaymentMethod.Cash;
        var receipt = await service.CreateAsync(request); var id = receipt.Appointments[0].Id;
        var action = new UnattendedAppointmentRequest(Guid.NewGuid().ToString(), "Patient did not arrive by clinic close");
        var closing = new DateTimeOffset(2030, 2, 4, 20, 0, 0, TimeSpan.Zero);
        foreach (var now in new[] { start.AddHours(2), closing.AddTicks(-1), closing })
        {
            clinicClock.Now = now;
            Assert.Empty(await service.AssessmentNoShowEligibleIdsAsync([id]));
            Assert.False(Assert.Single((await service.CheckoutReviewAsync()).Items).CanMarkNoShow);
            Assert.Equal("Booking.NoShowTooEarly", (await Assert.ThrowsAsync<BookingRuleException>(() => service.CloseUnattendedAsync(id, true, action, "reception"))).Code);
        }
        clinicClock.Now = closing.AddMilliseconds(1);
        Assert.Contains(id, await service.AssessmentNoShowEligibleIdsAsync([id]));
        Assert.True(Assert.Single((await service.CheckoutReviewAsync()).Items).CanMarkNoShow);
        Assert.True((await new AppointmentService(db, service).GetByIdAsync(id)).Value.CanMarkNoShow);
        Assert.Equal(AppointmentStatus.Pending, (await db.Appointments.FindAsync(id))!.Status);
        await service.CloseUnattendedAsync(id, true, action, "reception");
        await service.CloseUnattendedAsync(id, true, action, "reception");
        Assert.Equal(AppointmentStatus.NoShow, (await db.Appointments.FindAsync(id))!.Status);
        Assert.Equal(20, await db.Payments.SumAsync(p => p.Amount)); Assert.Single(await db.Invoices.ToListAsync());
        Assert.Equal(clinicClock.Now.UtcDateTime, Assert.Single(await db.AppointmentScheduleChanges.ToListAsync()).ChangedAt);
    }

    [Fact]
    public async Task Assessment_uses_a_working_hours_point_instead_of_requiring_an_hour_before_close()
    {
        var request = await QueuedAssessmentAsync(new(2030, 2, 4, 17, 55, 0, TimeSpan.Zero));
        Assert.True((await service.PreviewAsync(request)).CanSave); // 19:55 Cairo, five minutes before closing.
        request.StartsAt = [request.StartsAt[0].AddMinutes(5)];
        Assert.Contains("OutsideWorkingHours", (await service.PreviewAsync(request)).Appointments[0].Conflicts);
    }

    [Fact]
    public async Task Unarrived_assessments_including_legacy_hour_intervals_do_not_change_treatment_reservations()
    {
        var assessment = await service.CreateAsync(await QueuedAssessmentAsync());
        var historical = (await db.Appointments.FindAsync(assessment.Appointments[0].Id))!;
        historical.EndTime = historical.StartTime.AddHours(1); await db.SaveChangesAsync();
        var treatment = await OtherTreatment(1, start);
        Assert.True((await service.PreviewAsync(treatment)).CanSave);
        var saved = await service.CreateAsync(treatment);
        Assert.Equal(TimeSpan.FromHours(1), saved.Appointments[0].EndTime - saved.Appointments[0].StartTime);
        Assert.Equal("FixedDuration", saved.Appointments[0].TimingMode);
        Assert.Empty((await new RoomService(db).GetAvailableAsync(new() { StartsAt = [start] })).Value);
        Assert.Single((await new RoomService(db).GetAvailableAsync(new() { StartsAt = [start], AppointmentType = "Assessment" })).Value);
        var anotherAssessment = await QueuedAssessmentAsync();
        Assert.True((await service.PreviewAsync(anotherAssessment)).CanSave);
        Assert.Contains("RoomConflict", (await service.PreviewAsync(await OtherTreatment(1, start.AddMinutes(15)))) .Appointments[0].Conflicts);
        Assert.Equal(historical.StartTime.AddHours(1), historical.EndTime);
    }
}
