using Microsoft.EntityFrameworkCore;
using PTCenter.Application.Contracts.Rooms;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;
using PTCenter.Infrastructure.Services;
using Xunit;

namespace PTCenter.Tests;

public sealed partial class BookingDatabaseTests
{
    private async Task<Appointment> AddHistoricalRoomVisitAsync(AppointmentStatus status, bool checkedOut = false)
    {
        var appointment = new Appointment
        {
            PatientId = patientId, SeniorId = "senior", RoomId = 1, AppointmentType = "Session",
            StartTime = start.AddDays(-2).UtcDateTime, EndTime = start.AddDays(-2).AddHours(1).UtcDateTime,
            ActualCheckIn = start.AddDays(-2).UtcDateTime,
            ActualCheckOut = checkedOut ? start.AddDays(-2).AddMinutes(30).UtcDateTime : null,
            Status = status
        };
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment;
    }

    [Theory]
    [InlineData(AppointmentStatus.Completed, false)]
    [InlineData(AppointmentStatus.Cancelled, false)]
    [InlineData(AppointmentStatus.NoShow, false)]
    [InlineData(AppointmentStatus.Pending, false)]
    [InlineData(AppointmentStatus.InProgress, true)]
    public async Task Inactive_or_departed_visits_do_not_hold_rooms_or_block_the_next_arrival(AppointmentStatus status, bool checkedOut)
    {
        var historical = await AddHistoricalRoomVisitAsync(status, checkedOut);
        var rooms = new RoomService(db);
        Assert.False(ClinicalCapacity.Occupied(historical));
        var room = (await rooms.GetByIdAsync(1)).Value;
        Assert.Equal(StatusRoom.Available, room.Status);
        Assert.Equal(0, room.CurrentLoad);
        Assert.Empty(room.Occupants);
        Assert.Equal(historical.Id, Assert.Single(room.VisitIssues).AppointmentId);
        Assert.Equal(historical.ActualCheckIn, room.VisitIssues[0].ActualCheckIn);
        Assert.Equal(historical.ActualCheckOut, room.VisitIssues[0].ActualCheckOut);
        Assert.Equal(StatusRoom.Available, Assert.Single((await rooms.GetAllAsync()).Value).Status);
        Assert.Single((await rooms.GetAvailableAsync(new() { StartsAt = [start] })).Value);

        var receipt = await service.CreateAsync(Assessment());
        await ArriveForTest(receipt.Appointments.Single().Id);
        room = (await rooms.GetByIdAsync(1)).Value;
        Assert.Equal(StatusRoom.Occupied, room.Status);
        Assert.Equal(receipt.Appointments.Single().Id, Assert.Single(room.Occupants).AppointmentId);
    }

    [Fact]
    public async Task Only_active_arrivals_count_as_occupants_and_treatment_end_keeps_the_room_until_departure()
    {
        await AddHistoricalRoomVisitAsync(AppointmentStatus.Completed);
        await AddHistoricalRoomVisitAsync(AppointmentStatus.Cancelled);
        await AddHistoricalRoomVisitAsync(AppointmentStatus.InProgress, checkedOut: true);
        var active = await AddHistoricalRoomVisitAsync(AppointmentStatus.InProgress);
        active.TreatmentStartedAt = active.ActualCheckIn;
        active.TreatmentEndedAt = active.ActualCheckIn!.Value.AddMinutes(30);
        await db.SaveChangesAsync();

        var rooms = new RoomService(db);
        var room = (await rooms.GetByIdAsync(1)).Value;
        Assert.Equal(StatusRoom.Occupied, room.Status);
        Assert.Equal(1, room.CurrentLoad);
        var occupant = Assert.Single(room.Occupants);
        Assert.Equal(active.Id, occupant.AppointmentId);
        Assert.Equal("TreatmentFinished", occupant.State);

        await service.TransitionAsync(active.Id, AppointmentStatus.Completed);
        room = (await rooms.GetByIdAsync(1)).Value;
        Assert.Equal(StatusRoom.Available, room.Status);
        Assert.Empty(room.Occupants);
        Assert.NotNull(active.ActualCheckOut);
    }

    [Fact]
    public async Task A_checked_out_visit_with_stale_active_status_does_not_reserve_its_old_slot_or_block_maintenance()
    {
        var appointment = await AddHistoricalRoomVisitAsync(AppointmentStatus.InProgress, checkedOut: true);
        appointment.StartTime = start.UtcDateTime;
        appointment.EndTime = start.AddHours(1).UtcDateTime;
        await db.SaveChangesAsync();
        var rooms = new RoomService(db);
        Assert.Single((await rooms.GetAvailableAsync(new() { StartsAt = [start] })).Value);
        Assert.DoesNotContain("RoomConflict", (await service.PreviewAsync(Assessment())).Appointments.Single().Conflicts);
        Assert.True((await rooms.UpdateMaintenanceAsync(1, true)).IsSuccess);
        Assert.Equal(StatusRoom.Maintenance, (await rooms.GetByIdAsync(1)).Value.Status);
        Assert.Empty((await rooms.GetAvailableAsync(new() { StartsAt = [start] })).Value);
    }

    [Theory]
    [InlineData(AppointmentStatus.Pending, false, AppointmentStatus.InProgress)]
    [InlineData(AppointmentStatus.InProgress, true, AppointmentStatus.InProgress)]
    [InlineData(AppointmentStatus.Completed, false, AppointmentStatus.Completed)]
    public async Task Attendance_actions_do_not_silently_accept_or_overwrite_inconsistent_timestamps(
        AppointmentStatus originalStatus, bool checkedOut, AppointmentStatus requestedStatus)
    {
        var appointment = await AddHistoricalRoomVisitAsync(originalStatus, checkedOut);
        appointment.StartTime = start.UtcDateTime;
        appointment.EndTime = start.AddHours(1).UtcDateTime;
        var originalCheckIn = appointment.ActualCheckIn;
        var originalCheckOut = appointment.ActualCheckOut;
        await db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<BookingRuleException>(() => service.TransitionAsync(appointment.Id, requestedStatus));
        Assert.Equal("Booking.ClinicalStateReviewRequired", error.Code);
        await db.Entry(appointment).ReloadAsync();
        Assert.Equal(originalStatus, appointment.Status);
        Assert.Equal(originalCheckIn, appointment.ActualCheckIn);
        Assert.Equal(originalCheckOut, appointment.ActualCheckOut);
    }

    [Fact]
    public async Task Active_occupancy_and_selected_time_availability_are_reported_separately_with_capacity_limits()
    {
        var request = Treatment(await PlanAsync(), 1); request.Deposit = 100; request.PaymentMethod = PaymentMethod.Cash;
        var receipt = await service.CreateAsync(request);
        await ArriveForTest(receipt.Appointments.Single().Id);
        var rooms = new RoomService(db);
        Assert.Empty((await rooms.GetAvailableAsync(new() { StartsAt = [start] })).Value);
        Assert.Empty((await rooms.GetAvailableAsync(new() { StartsAt = [start.AddMinutes(30)] })).Value);
        Assert.Empty((await rooms.GetAvailableAsync(new() { StartsAt = [start.AddDays(1), start] })).Value);

        var future = Assert.Single((await rooms.GetAvailableAsync(new() { StartsAt = [start.AddHours(1)] })).Value);
        Assert.True(future.AvailableForRequestedTimes);
        Assert.Equal(StatusRoom.Occupied, future.Status);
        Assert.Equal(1, future.CurrentLoad);
        Assert.Equal(receipt.Appointments.Single().Id, Assert.Single(future.Occupants).AppointmentId);
        Assert.Null((await rooms.GetByIdAsync(1)).Value.AvailableForRequestedTimes);

        (await db.Rooms.FindAsync(1))!.Capacity = 2;
        await db.SaveChangesAsync();
        var spareCapacity = Assert.Single((await rooms.GetAvailableAsync(new() { StartsAt = [start] })).Value);
        Assert.True(spareCapacity.AvailableForRequestedTimes);
        Assert.Equal(StatusRoom.Occupied, spareCapacity.Status);
        Assert.Equal(1, spareCapacity.CurrentLoad);
    }

    [Fact]
    public async Task Booking_rechecks_capacity_after_a_successful_preview()
    {
        var proposed = await OtherTreatment(1, start);
        Assert.True((await service.PreviewAsync(proposed)).CanSave);
        await service.CreateAsync(await OtherTreatment(1, start));
        var error = await Assert.ThrowsAsync<BookingRuleException>(() => service.CreateAsync(proposed));
        Assert.Equal("Booking.Validation", error.Code);
        Assert.Contains("RoomConflict", error.Message);
        Assert.Single(await db.Appointments.ToListAsync());
    }

    [Fact]
    public async Task A_future_booking_does_not_bypass_physical_capacity_at_check_in_for_a_different_patient()
    {
        var first = await service.CreateAsync(await OtherTreatment(1, start));
        var future = await service.CreateAsync(await OtherTreatment(1, start.AddDays(1)));
        await ArriveForTest(first.Appointments.Single().Id);
        var error = await Assert.ThrowsAsync<BookingRuleException>(() => ArriveForTest(future.Appointments.Single().Id));
        Assert.Equal("Booking.ActualOccupancy", error.Code);
        Assert.Null((await db.Appointments.FindAsync(future.Appointments.Single().Id))!.ActualCheckIn);
        Assert.Equal(1, (await new RoomService(db).GetByIdAsync(1)).Value.CurrentLoad);

        await FinishClinicalForTest(first.Appointments.Single().Id);
        await service.TransitionAsync(first.Appointments.Single().Id, AppointmentStatus.Completed);
        await ArriveForTest(future.Appointments.Single().Id);
        Assert.Equal(1, (await new RoomService(db).GetByIdAsync(1)).Value.CurrentLoad);
    }

    [Fact]
    public async Task Treatment_start_rechecks_actual_room_capacity_and_ignores_inactive_historical_visits()
    {
        var booked = await service.CreateAsync(await OtherTreatment(1, start));
        var id = booked.Appointments.Single().Id;
        await ArriveForTest(id);
        var otherVisit = await AddHistoricalRoomVisitAsync(AppointmentStatus.InProgress);
        var clinical = Clinical();
        var error = await Assert.ThrowsAsync<ClinicalRuleException>(() => clinical.StartAsync(id, "doctor", false));
        Assert.Equal("Doctor.CapacityOrEligibility", error.Code);
        Assert.Null((await db.Appointments.FindAsync(id))!.TreatmentStartedAt);

        otherVisit.Status = AppointmentStatus.Completed;
        await db.SaveChangesAsync();
        var started = await clinical.StartAsync(id, "doctor", false);
        Assert.Equal("Treating", started.Visit.State);
        Assert.Null(otherVisit.ActualCheckOut);
    }
}
