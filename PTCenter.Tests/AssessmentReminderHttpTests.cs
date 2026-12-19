using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;
using PTCenter.Infrastructure.Persistence;
using Xunit;

namespace PTCenter.Tests;

public class AssessmentReminderHttpTests
{
    [Fact]
    public async Task Legacy_draft_reminder_resolves_through_the_shared_inbox_and_checks_current_senior_assignment()
    {
        using var host = new BookingTestHost();
        await DoctorWorkspaceFixture.SeedAsync(host);
        using var reception = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        await ReceptionAccessFixture.LoginAsync(reception);
        int assessmentId;
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var senior = await db.Users.Where(u => u.UserName == "clinical.senior").Select(u => u.Id).SingleAsync();
            var draft = new Assessment { PatientId = 1, SeniorId = senior, Diagnosis = "Legacy unsigned draft", ConditionType = "Physio", Priority = "Routine" };
            db.Assessments.Add(draft); await db.SaveChangesAsync(); assessmentId = draft.Id;
        }
        Assert.Equal(HttpStatusCode.OK, (await reception.PostAsJsonAsync("/api/Bookings/patients/1/assessment-follow-up", new {})).StatusCode);
        using var seniorClient = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        await DoctorWorkspaceFixture.LoginAsync(seniorClient, "clinical.senior");
        var page = await seniorClient.GetFromJsonAsync<JsonElement>("/api/notifications?category=clinical");
        var notificationId = Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt64();
        var target = await seniorClient.GetFromJsonAsync<JsonElement>($"/api/notifications/{notificationId}/target");
        Assert.Equal("assessment", target.GetProperty("type").GetString());
        Assert.Equal(assessmentId, target.GetProperty("assessmentId").GetInt32());
        Assert.Equal(1, target.GetProperty("patientId").GetInt32());
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var other = await db.Users.Where(u => u.UserName == "clinical.otherSenior").Select(u => u.Id).SingleAsync();
            (await db.Assessments.SingleAsync(a => a.Id == assessmentId)).SeniorId = other;
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.NotFound, (await seniorClient.GetAsync($"/api/notifications/{notificationId}/target")).StatusCode);
    }

    [Fact]
    public async Task Reminder_is_durable_scoped_to_assigned_senior_and_opens_existing_visit()
    {
        using var host = new BookingTestHost();
        using var reception = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        await DoctorWorkspaceFixture.SeedAsync(host);
        await ReceptionAccessFixture.LoginAsync(reception);
        int visitId; string senior;
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            senior = await db.Users.Where(u => u.UserName == "clinical.senior").Select(u => u.Id).SingleAsync();
            var visit = new Appointment { PatientId = 1, SeniorId = senior, RoomId = 1, AppointmentType = "Assessment",
                StartTime = new(2030,2,1,10,0,0,DateTimeKind.Utc), EndTime = new(2030,2,1,11,0,0,DateTimeKind.Utc),
                Status = AppointmentStatus.Completed, ActualCheckIn = new(2030,2,1,10,0,0,DateTimeKind.Utc), ActualCheckOut = new(2030,2,1,11,0,0,DateTimeKind.Utc) };
            db.Appointments.Add(visit); await db.SaveChangesAsync(); visitId = visit.Id;
        }
        var reminders = await Task.WhenAll(Enumerable.Range(0,3).Select(_ => reception.PostAsJsonAsync("/api/Bookings/patients/1/assessment-follow-up",new {})));
        Assert.All(reminders, response => Assert.Equal(HttpStatusCode.OK,response.StatusCode));
        Assert.Equal(HttpStatusCode.Conflict,(await reception.PostAsJsonAsync("/api/Bookings/checkout-review/complete",new {})).StatusCode);
        using var assigned = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        await DoctorWorkspaceFixture.LoginAsync(assigned,"clinical.senior");
        Assert.Equal(1,(await assigned.GetFromJsonAsync<JsonElement>("/api/notifications/badge")).GetProperty("unread").GetInt32());
        var page = await assigned.GetFromJsonAsync<JsonElement>("/api/notifications?category=clinical");
        var row = Assert.Single(page.GetProperty("items").EnumerateArray()); var id = row.GetProperty("id").GetInt32();
        Assert.Equal("AssessmentClosureRequired",row.GetProperty("kind").GetString());
        var target = await assigned.GetFromJsonAsync<JsonElement>($"/api/notifications/{id}/target");
        Assert.Equal(visitId,Assert.Single(target.GetProperty("visits").EnumerateArray()).GetProperty("appointmentId").GetInt32());
        Assert.Empty((await assigned.GetFromJsonAsync<JsonElement>("/api/notifications?category=finance")).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden,(await assigned.PostAsJsonAsync("/api/Bookings/checkout-review/complete",new {})).StatusCode);
        await DoctorWorkspaceFixture.LoginAsync(assigned,"clinical.otherSenior");
        Assert.Equal(0,(await assigned.GetFromJsonAsync<JsonElement>("/api/notifications/badge")).GetProperty("unread").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound,(await assigned.GetAsync($"/api/notifications/{id}/target")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await assigned.PutAsJsonAsync($"/api/notifications/{id}/read",new {})).StatusCode);
        await DoctorWorkspaceFixture.LoginAsync(assigned,"clinical.senior");
        Assert.Equal(HttpStatusCode.OK,(await assigned.PutAsJsonAsync($"/api/notifications/{id}/read",new {})).StatusCode);
        await reception.PostAsJsonAsync("/api/Bookings/patients/1/assessment-follow-up",new {});
        Assert.Equal(0,(await assigned.GetFromJsonAsync<JsonElement>("/api/notifications/badge")).GetProperty("unread").GetInt32());
        Assert.Equal(1,(await assigned.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("total").GetInt32());
        using var anonymous = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        Assert.Equal(HttpStatusCode.Unauthorized,(await anonymous.GetAsync("/api/notifications")).StatusCode);
    }
}
