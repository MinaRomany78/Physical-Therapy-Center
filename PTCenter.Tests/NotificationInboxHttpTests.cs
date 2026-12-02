using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PTCenter.Api.Controllers;
using PTCenter.Application.Contracts.Doctor;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;
using PTCenter.Infrastructure.Persistence;
using Xunit;

namespace PTCenter.Tests;

public class NotificationInboxHttpTests
{
    private const string Inbox = "/api/notifications";

    [Fact]
    public async Task Arrival_is_private_persistent_and_distinct_from_booking_and_read_state()
    {
        using var host = new BookingTestHost();
        await DoctorWorkspaceFixture.SeedAsync(host);
        var appointment = await DoctorWorkspaceFixture.BookAsync(host);
        using var reception = Client(host);
        await ReceptionAccessFixture.LoginAsync(reception);
        using var doctor = Client(host);
        var token = await DoctorWorkspaceFixture.LoginAsync(doctor, "access.doctor");
        using var other = Client(host);
        await DoctorWorkspaceFixture.LoginAsync(other, "clinical.otherdoctor");
        using var secondDevice = Client(host);
        await DoctorWorkspaceFixture.LoginAsync(secondDevice, "access.doctor");
        using var live = await RealtimeRefreshHttpTests.Connect(host, token);
        using var otherDevice = await RealtimeRefreshHttpTests.Connect(host, token);

        var before = (await doctor.GetFromJsonAsync<InboxBadge>(Inbox + "/badge"))!;
        Assert.True(before.Through > 0);
        Assert.Empty((await Page(other)).Items);
        var path = $"/api/Receptionist/appointments/{appointment}/status";
        Assert.False((await reception.PutAsJsonAsync(path, AppointmentStatus.Completed)).IsSuccessStatusCode);
        Assert.Equal(before, await doctor.GetFromJsonAsync<InboxBadge>(Inbox + "/badge"));

        host.Clock.Now = new(2030, 2, 4, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(HttpStatusCode.OK, (await reception.PutAsJsonAsync(path, AppointmentStatus.InProgress)).StatusCode);
        var arrival = Assert.Single((await Page(doctor)).Items, item => item.Kind == InboxKind.TreatmentArrived);
        Assert.Equal(HttpStatusCode.OK, (await reception.PutAsJsonAsync(path, AppointmentStatus.InProgress)).StatusCode);
        Assert.Single((await Page(doctor)).Items, item => item.Kind == InboxKind.TreatmentArrived);
        await Wakeup(live);
        await Wakeup(otherDevice);

        Assert.Empty((await Page(other)).Items);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Inbox}/{arrival.Id}/target")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsync($"{Inbox}/{arrival.Id}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await secondDevice.GetAsync($"{Inbox}/{arrival.Id}/target")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await doctor.GetAsync(Inbox + "?limit=51")).StatusCode);
        var first = await Page(doctor, "?limit=1");
        Assert.Equal(arrival.Id, Assert.Single(first.Items).Id);
        var next = await Page(doctor, $"?limit=1&before={first.NextBefore}");
        Assert.True(Assert.Single(next.Items).Id < arrival.Id);

        var mark = await doctor.PutAsJsonAsync(Inbox + "/read-all", new ReadInboxSnapshot(before.Through));
        Assert.Equal(new InboxBadge(1, arrival.Id), await mark.Content.ReadFromJsonAsync<InboxBadge>());
        Assert.Equal(arrival.Id, Assert.Single((await Page(secondDevice, "?unread=true")).Items).Id);
        Assert.Equal(HttpStatusCode.OK, (await secondDevice.PutAsync($"{Inbox}/{arrival.Id}/read", null)).StatusCode);
        var readAt = Assert.Single((await Page(doctor)).Items, item => item.Id == arrival.Id).ReadAt;
        Assert.NotNull(readAt);
        Assert.Equal(HttpStatusCode.OK, (await doctor.PutAsync($"{Inbox}/{arrival.Id}/read", null)).StatusCode);
        Assert.Equal(readAt, Assert.Single((await Page(doctor)).Items, item => item.Id == arrival.Id).ReadAt);
        Assert.Empty((await Page(doctor, "?unread=true")).Items);

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(AppointmentStatus.InProgress, await db.Appointments.Where(a => a.Id == appointment).Select(a => a.Status).SingleAsync());
        Assert.Equal(readAt, await db.InboxNotifications.Where(n => n.Id == arrival.Id).Select(n => n.ReadAt).SingleAsync());
    }

    [Fact]
    public async Task Inbox_denies_anonymous_and_patient_identities()
    {
        using var host = new BookingTestHost();
        using var client = Client(host);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Inbox + "/badge")).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", await host.TokenAsync("Patient"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Inbox + "/badge")).StatusCode);
    }

    [Fact]
    public async Task A_failed_inbox_insert_rolls_back_the_actual_check_in()
    {
        using var host = new BookingTestHost();
        await DoctorWorkspaceFixture.SeedAsync(host);
        var appointment = await DoctorWorkspaceFixture.BookAsync(host);
        using var reception = Client(host);
        await ReceptionAccessFixture.LoginAsync(reception);
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER RejectSyntheticArrival BEFORE INSERT ON InboxNotifications
                WHEN NEW.Kind = 'TreatmentArrived'
                BEGIN SELECT RAISE(ABORT, 'Synthetic inbox failure'); END
                """);
        }

        await Assert.ThrowsAsync<DbUpdateException>(() => reception.PutAsJsonAsync(
            $"/api/Receptionist/appointments/{appointment}/status", AppointmentStatus.InProgress));

        using var verification = host.Services.CreateScope();
        var current = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = await current.Appointments.SingleAsync(a => a.Id == appointment);
        Assert.Equal(AppointmentStatus.Pending, saved.Status);
        Assert.Null(saved.ActualCheckIn);
        Assert.False(await current.InboxNotifications.AnyAsync(n => n.Kind == InboxKind.TreatmentArrived));
    }

    [Fact]
    public async Task Reassessment_routes_by_eligibility_and_survives_as_a_current_result()
    {
        using var host = new BookingTestHost();
        await DoctorWorkspaceFixture.SeedAsync(host);
        var appointment = await DoctorWorkspaceFixture.BookAsync(host);
        using var doctor = Client(host);
        await DoctorWorkspaceFixture.LoginAsync(doctor, "access.doctor");
        using var senior = Client(host);
        await DoctorWorkspaceFixture.LoginAsync(senior, "clinical.senior");
        using var alternate = Client(host);
        await DoctorWorkspaceFixture.LoginAsync(alternate, "clinical.otherSenior");
        using var female = Client(host);
        await DoctorWorkspaceFixture.LoginAsync(female, "clinical.femaleSenior");
        using var reception = Client(host);
        await ReceptionAccessFixture.LoginAsync(reception);

        const string endpoint = "/api/ReassessmentRequests";
        var request = new RequestReassessment("inbox-review", "PlanReview", "Synthetic review notes", "Continue");
        var response = await doctor.PostAsJsonAsync($"{endpoint}/appointments/{appointment}", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var review = (await response.Content.ReadFromJsonAsync<ReassessmentView>())!;
        Assert.Equal(HttpStatusCode.OK, (await doctor.PostAsJsonAsync($"{endpoint}/appointments/{appointment}", request)).StatusCode);
        var item = Assert.Single((await Page(senior)).Items, n => n.Kind == InboxKind.ReviewRequested);
        var alternateItem = Assert.Single((await Page(alternate)).Items, n => n.Kind == InboxKind.ReviewRequested);
        Assert.DoesNotContain((await Page(female)).Items, n => n.Kind == InboxKind.ReviewRequested);
        Assert.Equal("Requested", (await senior.GetFromJsonAsync<InboxTarget>($"{Inbox}/{item.Id}/target"))!.State);
        await senior.PutAsync($"{Inbox}/{item.Id}/read", null);
        Assert.Equal("Requested", (await senior.GetFromJsonAsync<InboxTarget>($"{Inbox}/{item.Id}/target"))!.State);

        response = await senior.PostAsJsonAsync($"{endpoint}/{review.Id}/start", new StartReassessment(review.Version));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var started = (await response.Content.ReadFromJsonAsync<ReassessmentView>())!;
        Assert.Equal(HttpStatusCode.NotFound, (await alternate.GetAsync($"{Inbox}/{alternateItem.Id}/target")).StatusCode);
        response = await senior.PostAsJsonAsync($"{endpoint}/{review.Id}/complete", new CompleteReassessment(
            started.Version, "Synthetic result", "Discharge", review.Diagnosis, review.DoctorId,
            review.PrescribedSessions, review.FrequencyPerWeek, review.TreatmentType, null));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var result = Assert.Single((await Page(doctor)).Items, n => n.Kind == InboxKind.ReviewCompleted);
        var receptionResult = Assert.Single((await Page(reception)).Items, n => n.Kind == InboxKind.ReviewCompleted);
        Assert.DoesNotContain((await Page(senior)).Items, n => n.Kind == InboxKind.ReviewCompleted);
        foreach (var (employee, id) in new[] { (doctor, result.Id), (reception, receptionResult.Id) })
        {
            var target = await employee.GetFromJsonAsync<InboxTarget>($"{Inbox}/{id}/target");
            Assert.Equal(review.Id, target!.ReviewId);
            Assert.Equal("Completed", target.State);
            Assert.Equal("Discharge", target.Decision);
        }
    }

    private static HttpClient Client(BookingTestHost host) =>
        host.CreateClient(new() { BaseAddress = new("https://localhost") });

    private static async Task<InboxPage> Page(HttpClient client, string query = "") =>
        (await client.GetFromJsonAsync<InboxPage>(Inbox + query))!;

    private static async Task Wakeup(WebSocket socket)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (await RealtimeRefreshHttpTests.Receive(socket, timeout.Token) is { } message)
        {
            if (message["target"]?.GetValue<string>() != "NotificationsChanged") continue;
            Assert.Empty(message["arguments"]!.AsArray());
            return;
        }
        Assert.Fail("The recipient connection closed before the inbox wake-up.");
    }
}
