using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using PTCenter.Infrastructure.Persistence;

namespace PTCenter.Api.Realtime;

public sealed record ResourceInvalidation(string Resource, int[]? PatientIds);
public sealed record ClinicInvalidation(Guid EventId, Guid? OperationId, DateTimeOffset CommittedAt, ResourceInvalidation[] Changes);

public sealed class ClinicChangeDispatcher(ClinicConnections connections, IServiceScopeFactory scopes,
    IHubContext<ClinicChangesHub> hub, TimeProvider clock, ILogger<ClinicChangeDispatcher> logger)
    : BackgroundService, ICommittedClinicChangeSink
{
    private sealed record Notification(CommittedClinicChanges Commit, DateTimeOffset At, Guid Id);
    private readonly Channel<Notification> queue = Channel.CreateBounded<Notification>(
        new BoundedChannelOptions(256) { SingleReader = true });
    private int overflow;

    public void Enqueue(CommittedClinicChanges changes)
    {
        if (connections.Active.IsEmpty) return;
        if (!queue.Writer.TryWrite(new(changes, clock.GetUtcNow(), Guid.NewGuid())))
            Interlocked.Exchange(ref overflow, 1);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var item in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                if (Interlocked.Exchange(ref overflow, 0) != 0)
                {
                    logger.LogWarning("Clinic refresh backlog exceeded capacity. Connected clients will reconcile after reconnecting.");
                    ReconnectClients();
                }
                await Dispatch(item, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                logger.LogWarning("Clinic refresh delivery failed ({Type}). Connected clients will reconcile after reconnecting. {Trace}",
                    error.GetType().Name, error.StackTrace);
                ReconnectClients();
            }
        }
    }

    private void ReconnectClients()
    {
        foreach (var connection in connections.Active.Values) connection.Abort();
    }

    private async Task Dispatch(Notification item, CancellationToken ct)
    {
        var recipients = connections.Active.ToArray();
        if (recipients.Length == 0) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var userIds = recipients.Select(pair => pair.Value.UserId).Distinct().ToArray();
        var active = await db.Users.Where(user => userIds.Contains(user.Id) && user.IsActive)
            .Select(user => new { user.Id, user.Gender }).ToDictionaryAsync(user => user.Id, user => user.Gender, ct);
        var roles = (await (from userRole in db.UserRoles
                            join role in db.Roles on userRole.RoleId equals role.Id
                            where userIds.Contains(userRole.UserId)
                            select new { userRole.UserId, role.Name }).ToListAsync(ct)).ToLookup(row => row.UserId, row => row.Name);
        var projection = await ClinicInvalidationScope.Create(db, item.Commit.Writes, ct);
        foreach (var (id, connection) in recipients)
        {
            if (connection.Closed.IsCancellationRequested) continue;
            if (!active.TryGetValue(connection.UserId, out var gender) || !connection.Roles.SetEquals(roles[connection.UserId]))
            {
                connection.Abort();
                continue;
            }

            var changes = projection.For(connection, gender);
            if (changes.Length != 0)
                await hub.Clients.Client(id).SendAsync("ClinicChanged",
                    new ClinicInvalidation(item.Id, item.Commit.OperationId, item.At, changes), ct);
        }
    }
}
