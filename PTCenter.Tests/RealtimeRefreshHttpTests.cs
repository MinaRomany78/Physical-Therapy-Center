using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PTCenter.Domain.Entities.Enums;
using PTCenter.Infrastructure.Persistence;
using Xunit;

namespace PTCenter.Tests;

public class RealtimeRefreshHttpTests
{
    [Fact]
    public async Task Committed_arrival_reaches_assigned_Doctor_and_Senior_but_not_an_unassigned_Doctor()
    {
        using var host = new BookingTestHost();
        using var reception = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        await DoctorWorkspaceFixture.SeedAsync(host);
        var id = await DoctorWorkspaceFixture.BookAsync(host);
        await ReceptionAccessFixture.LoginAsync(reception);
        using var doctor = await Connect(host, await Login(host, "access.doctor"));
        using var other = await Connect(host, await Login(host, "clinical.otherdoctor"));
        using var senior = await Connect(host, await Login(host, "clinical.senior"));
        host.Clock.Now = new(2030, 2, 4, 10, 0, 0, TimeSpan.Zero);

        var operationId = Guid.NewGuid().ToString();
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/Receptionist/appointments/{id}/status")
        { Content = JsonContent.Create(AppointmentStatus.InProgress) };
        request.Headers.Add("X-Clinic-Operation", operationId);
        Assert.Equal(HttpStatusCode.OK, (await reception.SendAsync(request)).StatusCode);
        var assigned = await Change(doctor);
        var clinical = await Change(senior);
        Assert.Equal(operationId, assigned["operationId"]!.GetValue<string>());
        Assert.Equal(assigned["eventId"]!.GetValue<string>(), clinical["eventId"]!.GetValue<string>());
        Assert.Contains(assigned["changes"]!.AsArray(), c => c!["resource"]!.GetValue<string>() == "appointments" &&
            c["patientIds"]!.AsArray().Single()!.GetValue<int>() == 1);
        Assert.All(assigned.AsObject(), property => Assert.Contains(property.Key, new[] { "operationId", "eventId", "committedAt", "changes" }));
        await NoChange(other);
    }

    [Fact]
    public async Task Rollback_validation_and_idempotent_replay_do_not_publish_success()
    {
        using var host = new BookingTestHost();
        using var reception = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        await DoctorWorkspaceFixture.SeedAsync(host);
        var id = await DoctorWorkspaceFixture.BookAsync(host);
        await ReceptionAccessFixture.LoginAsync(reception);
        using var listener = await Connect(host, await Login(host, "access.doctor"));

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var row = await db.Appointments.SingleAsync(a => a.Id == id);
            row.Status = AppointmentStatus.Cancelled;
            await db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }
        var failed = await reception.PutAsJsonAsync($"/api/Receptionist/appointments/{id}/status", AppointmentStatus.Completed);
        Assert.False(failed.IsSuccessStatusCode);
        await NoChange(listener);

        using var active = await Connect(host, await Login(host, "access.doctor"));
        host.Clock.Now = new(2030, 2, 4, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(HttpStatusCode.OK, (await reception.PutAsJsonAsync($"/api/Receptionist/appointments/{id}/status", AppointmentStatus.InProgress)).StatusCode);
        await Change(active);
        Assert.Equal(HttpStatusCode.OK, (await reception.PutAsJsonAsync($"/api/Receptionist/appointments/{id}/status", AppointmentStatus.InProgress)).StatusCode);
        await NoChange(active);
    }

    [Fact]
    public async Task Hub_denies_non_staff_and_closes_a_deactivated_connection()
    {
        using var host = new BookingTestHost();
        using var client = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        await DoctorWorkspaceFixture.SeedAsync(host);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/realtime/negotiate", null)).StatusCode);
        await ReceptionAccessFixture.LoginAsync(client, "Patient");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/realtime/negotiate", null)).StatusCode);
        var token = await Login(host, "access.doctor");
        using var doctor = await Connect(host, token);

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(u => u.UserName == "access.doctor");
            user.IsActive = false;
            await db.SaveChangesAsync();
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var closure = await Receive(doctor, timeout.Token);
        Assert.True(closure is null || closure["type"]!.GetValue<int>() == 7);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/realtime/negotiate", null)).StatusCode);
    }

    private static async Task<string> Login(BookingTestHost host, string user)
    {
        using var client = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        return await DoctorWorkspaceFixture.LoginAsync(client, user);
    }

    internal static async Task<WebSocket> Connect(BookingTestHost host, string token)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var client = host.Server.CreateWebSocketClient();
        var socket = await client.ConnectAsync(new Uri($"wss://localhost/api/realtime?access_token={Uri.EscapeDataString(token)}"), timeout.Token);
        await socket.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e"), WebSocketMessageType.Text, true, timeout.Token);
        Assert.Empty((await Receive(socket, timeout.Token))!.AsObject());
        return socket;
    }

    internal static async Task<JsonNode?> Receive(WebSocket socket, CancellationToken token)
    {
        var buffer = new byte[4096];
        using var data = new MemoryStream();
        while (true)
        {
            var frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
            if (frame.MessageType == WebSocketMessageType.Close) return null;
            data.Write(buffer, 0, frame.Count);
            if (frame.EndOfMessage)
                return JsonNode.Parse(Encoding.UTF8.GetString(data.ToArray()).Split('\u001e')[0]);
        }
    }

    private static async Task<JsonNode> Change(WebSocket socket)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        JsonNode? message;
        do { message = await Receive(socket, timeout.Token); }
        while (message is not null && message["target"]?.GetValue<string>() != "ClinicChanged");
        Assert.Equal("ClinicChanged", message?["target"]?.GetValue<string>());
        return message!["arguments"]![0]!;
    }

    private static async Task NoChange(WebSocket socket)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            while (await Receive(socket, timeout.Token) is { } message)
                Assert.NotEqual("ClinicChanged", message["target"]?.GetValue<string>());
        });
    }
}
