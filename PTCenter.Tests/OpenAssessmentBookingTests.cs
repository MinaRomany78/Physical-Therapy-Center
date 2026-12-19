using Microsoft.EntityFrameworkCore;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;
using PTCenter.Infrastructure.Services;
using Xunit;

namespace PTCenter.Tests;

public sealed partial class BookingDatabaseTests
{
    [Fact]
    public async Task Departed_unsigned_assessment_blocks_preview_and_commit_without_another_charge()
    {
        var original = Assessment("Paid"); original.UnitPrice = 100; original.Deposit = 100; original.PaymentMethod = PaymentMethod.Cash;
        var receipt = await service.CreateAsync(original);
        var id = receipt.Appointments[0].Id;
        await ArriveForTest(id);
        await service.TransitionAsync(id, AppointmentStatus.Completed);
        clinicClock.Now = start.AddDays(3);
        var another = Assessment("Paid"); another.UnitPrice = 100; another.StartsAt = [start.AddDays(4)];
        var context = await service.ContextAsync(patientId);
        var open = Assert.Single(context.OpenAssessments);
        Assert.Equal(id, open.AppointmentId); Assert.True(open.RequiresSeniorResponse);
        Assert.Contains("AssessmentAlreadyBooked", (await service.PreviewAsync(another)).Errors);
        var error = await Assert.ThrowsAsync<BookingRuleException>(() => service.CreateAsync(another));
        Assert.Equal("Booking.AssessmentAlreadyBooked", error.Code);
        Assert.Single(await db.Appointments.ToListAsync()); Assert.Single(await db.Invoices.ToListAsync());
        Assert.Equal(100, Assert.Single(await db.Payments.ToListAsync()).Amount); Assert.Single(await db.BookingBatches.ToListAsync());
        Assert.Equal(receipt.IdempotencyKey, (await service.CreateAsync(original)).IdempotencyKey);
        var reminder = Assert.Single(await db.InboxNotifications.Where(n => n.Kind == InboxKind.AssessmentClosureRequired).ToListAsync()); Assert.Equal("senior", reminder.RecipientId);
        Assert.True(Assert.Single((await service.ContextAsync(patientId)).OpenAssessments).NotificationSent);
    }

    [Fact]
    public async Task Direct_commit_rejection_persists_the_senior_reminder_and_deduplicates_repeated_attempts()
    {
        var original = await service.CreateAsync(Assessment());
        clinicClock.Now = start.AddDays(2);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var another = Assessment(); another.StartsAt = [start.AddDays(3)];
            await Assert.ThrowsAsync<BookingRuleException>(() => service.CreateAsync(another));
            await service.FollowUpAssessmentAsync(patientId);
        }
        Assert.Single(await db.InboxNotifications.Where(n => n.Kind == InboxKind.AssessmentClosureRequired).ToListAsync());
        Assert.Single(await db.Appointments.ToListAsync()); Assert.Single(await db.Invoices.ToListAsync());
        Assert.Null((await db.Appointments.SingleAsync(a => a.Id == original.Appointments[0].Id)).ActualCheckOut);
    }

    [Fact]
    public async Task Future_assessment_blocks_duplicates_without_requesting_premature_signoff()
    {
        await service.CreateAsync(Assessment());
        var another = Assessment(); another.StartsAt = [start.AddDays(1)];
        Assert.Contains("AssessmentAlreadyBooked", (await service.PreviewAsync(another)).Errors);
        Assert.False(Assert.Single((await service.ContextAsync(patientId)).OpenAssessments).RequiresSeniorResponse);
        Assert.Empty(await db.InboxNotifications.Where(n => n.Kind == InboxKind.AssessmentClosureRequired).ToListAsync());
    }

    [Fact]
    public async Task Older_signed_assessment_does_not_hide_another_unsigned_assessment()
    {
        await PlanAsync();
        db.Appointments.Add(new Appointment { PatientId = patientId, SeniorId = "senior", RoomId = 1,
            AppointmentType = "Assessment", StartTime = start.AddDays(-3).UtcDateTime, EndTime = start.AddDays(-3).AddHours(1).UtcDateTime,
            Status = AppointmentStatus.Completed, ActualCheckIn = start.AddDays(-3).UtcDateTime, ActualCheckOut = start.AddDays(-3).AddHours(1).UtcDateTime });
        await db.SaveChangesAsync();
        var plan = await db.TreatmentPlans.Select(p => p.Id).SingleAsync();
        Assert.Contains("AssessmentAlreadyBooked", (await service.PreviewAsync(Treatment(plan, 1))).Errors);
    }

    [Fact]
    public async Task Legacy_unsigned_draft_also_blocks_booking_and_notifies_its_senior()
    {
        db.Assessments.Add(new Assessment { PatientId = patientId, SeniorId = "senior", Diagnosis = "Draft",
            AssessmentDate = start.AddDays(-5).UtcDateTime, ConditionType = "Physio", Priority = "Routine" });
        await db.SaveChangesAsync();
        Assert.Contains("AssessmentAlreadyBooked", (await service.PreviewAsync(Assessment())).Errors);
        Assert.Null(Assert.Single((await service.ContextAsync(patientId)).OpenAssessments).AppointmentId);
        Assert.Single(await db.InboxNotifications.Where(n => n.Kind == InboxKind.AssessmentClosureRequired).ToListAsync());
    }

    [Theory]
    [InlineData(AppointmentStatus.Cancelled)]
    [InlineData(AppointmentStatus.NoShow)]
    public async Task Cancelled_or_no_show_assessments_do_not_block_rebooking(AppointmentStatus status)
    {
        var original = await service.CreateAsync(Assessment());
        (await db.Appointments.SingleAsync(a => a.Id == original.Appointments[0].Id)).Status = status;
        await db.SaveChangesAsync();
        Assert.Empty((await service.ContextAsync(patientId)).OpenAssessments);
        Assert.DoesNotContain("AssessmentAlreadyBooked", (await service.PreviewAsync(Assessment())).Errors);
        Assert.Empty(await db.InboxNotifications.Where(n => n.Kind == InboxKind.AssessmentClosureRequired).ToListAsync());
    }

    [Fact]
    public async Task Clinical_signoff_releases_the_block_and_checkout_completes_the_daily_review()
    {
        var original = await service.CreateAsync(Assessment()); var id = original.Appointments[0].Id;
        await ArriveForTest(id);
        await service.CompleteAssessmentAsync(new() { AppointmentId = id, Diagnosis = "Signed clinical assessment",
            DoctorId = "doctor", NumberOfSessions = 3, FrequencyPerWeek = 2 }, "senior", false);
        Assert.Empty((await service.ContextAsync(patientId)).OpenAssessments);
        var item = Assert.Single((await service.CheckoutReviewAsync()).Items);
        Assert.Equal("Checkout", item.RequiredAction); Assert.True(item.CanCheckout);
        await service.TransitionAsync(id, AppointmentStatus.Completed);
        var completed = await service.CompleteCheckoutReviewAsync("reception"); Assert.True(completed.IsClosed);
        Assert.Equal("reception", (await db.ReceptionDayReviews.SingleAsync()).ReviewedBy);
    }

    [Fact]
    public async Task Checkout_review_carries_over_older_unsigned_visits_and_cannot_be_signed_early()
    {
        var original = await service.CreateAsync(Assessment()); var id = original.Appointments[0].Id;
        await ArriveForTest(id); await service.TransitionAsync(id, AppointmentStatus.Completed);
        clinicClock.Now = start.AddDays(5);
        var review = await service.CheckoutReviewAsync();
        Assert.False(review.CanCloseDay); var item = Assert.Single(review.Items);
        Assert.Equal(id, item.AppointmentId); Assert.Equal("SeniorSignoff", item.RequiredAction); Assert.False(item.CanCheckout);
        Assert.Equal("Booking.CheckoutReviewRequired", (await Assert.ThrowsAsync<BookingRuleException>(() => service.CompleteCheckoutReviewAsync("reception"))).Code);
        Assert.Empty(await db.ReceptionDayReviews.ToListAsync());
    }

    [Fact]
    public async Task Daily_review_reopens_if_another_unresolved_visit_is_booked_after_completion()
    {
        Assert.True((await service.CompleteCheckoutReviewAsync("reception")).IsClosed);
        var receipt = await service.CreateAsync(Assessment());
        var review = await service.CheckoutReviewAsync();
        Assert.False(review.IsClosed); Assert.False(review.CanCloseDay); Assert.NotNull(review.ReviewedAt);
        Assert.Equal(receipt.Appointments[0].Id, Assert.Single(review.Items).AppointmentId);
    }
}
