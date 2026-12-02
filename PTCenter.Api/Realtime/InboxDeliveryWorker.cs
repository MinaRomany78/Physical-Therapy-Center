using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using PTCenter.Api.Controllers;
using PTCenter.Infrastructure.Persistence;

namespace PTCenter.Api.Realtime;

internal sealed class InboxDeliveryWorker(IServiceScopeFactory scopes, ClinicConnections connections,
    IHubContext<ClinicChangesHub> hub, ILogger<InboxDeliveryWorker> logger) : BackgroundService
{
    private const int MaxAttempts = 8;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(failures == 0 ? 2 : Math.Min(60, Math.Pow(2, failures))), stoppingToken);
            try
            {
                await DeliverAsync(stoppingToken);
                failures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                if (failures == 0) logger.LogWarning("Notification delivery unavailable ({ErrorType}).", error.GetType().Name);
                failures = Math.Min(6, failures + 1);
            }
        }
    }

    private async Task DeliverAsync(CancellationToken ct)
    {
        var current = connections.Active.ToLookup(pair => pair.Value.UserId);
        if (current.Count == 0) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var now = DateTime.UtcNow;
        var batch = await db.InboxNotifications.AsNoTracking()
            .Where(n => n.DeliverAfter <= now && n.DeliveryAttempts < MaxAttempts)
            .OrderBy(n => n.DeliverAfter).ThenBy(n => n.Id).Take(200)
            .Select(n => new { n.Id, n.RecipientId, n.Audience, n.DeliveryVersion, n.DeliveryAttempts }).ToListAsync(ct);
        if (batch.Count == 0) return;

        var recipientIds = batch.Select(row => row.RecipientId).Distinct().ToArray();
        var active = await (from user in db.Users.AsNoTracking()
                            join membership in db.UserRoles on user.Id equals membership.UserId
                            join role in db.Roles on membership.RoleId equals role.Id
                            where recipientIds.Contains(user.Id) && user.IsActive
                            select new { user.Id, role.Name }).ToListAsync(ct);
        var rolesByUser = active.ToLookup(row => row.Id, row => row.Name!);
        foreach (var group in batch.GroupBy(row => row.RecipientId))
        {
            var roles = rolesByUser[group.Key].ToHashSet();
            var audiences = group.Select(row => row.Audience).ToHashSet();
            var recipients = current[group.Key].Where(pair => !pair.Value.Closed.IsCancellationRequested && pair.Value.Roles.SetEquals(roles))
                .Select(pair => pair.Key).ToArray();
            var permitted = audiences.Overlaps(roles) || audiences.Contains("Finance") && roles.Overlaps(NotificationAccess.FinanceRoles);
            var failed = false;
            if (permitted && recipients.Length > 0)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(4));
                    await hub.Clients.Clients(recipients).SendAsync("NotificationsChanged", cancellationToken: timeout.Token);
                }
                catch (Exception) when (!ct.IsCancellationRequested) { failed = true; }
            }

            foreach (var row in group)
            {
                var attempts = row.DeliveryAttempts + (failed ? 1 : 0);
                DateTime? next = failed && attempts < MaxAttempts ? DateTime.UtcNow.AddSeconds(Math.Min(60, Math.Pow(2, attempts))) : null;
                await db.InboxNotifications.Where(n => n.Id == row.Id && n.DeliveryVersion == row.DeliveryVersion &&
                        n.DeliveryAttempts == row.DeliveryAttempts && n.DeliverAfter != null)
                    .ExecuteUpdateAsync(set => set.SetProperty(n => n.DeliverAfter, next)
                        .SetProperty(n => n.DeliveryAttempts, attempts), ct);
                if (failed && attempts == MaxAttempts)
                    logger.LogWarning("A notification wake-up exhausted its retries. The inbox item remains available.");
            }
        }
    }
}
