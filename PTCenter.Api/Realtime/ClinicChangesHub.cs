using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using PTCenter.Api.Authorization;

namespace PTCenter.Api.Realtime;

[Authorize(Roles = ReceptionPermissions.StaffRead, AuthenticationSchemes = "Bearer")]
public sealed class ClinicChangesHub(ClinicConnections connections) : Hub
{
    public override Task OnConnectedAsync()
    {
        var context = Context;
        var user = context.User!;
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null)
            context.Abort();
        else
            connections.Active[context.ConnectionId] = new(userId,
                user.FindAll(ClaimTypes.Role).Select(claim => claim.Value).ToHashSet(),
                context.Abort, context.ConnectionAborted);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Active.TryRemove(Context.ConnectionId, out _);
        return base.OnDisconnectedAsync(exception);
    }
}

public sealed record ClinicConnection(string UserId, HashSet<string> Roles, Action Abort, CancellationToken Closed);

public sealed class ClinicConnections
{
    internal ConcurrentDictionary<string, ClinicConnection> Active { get; } = new();
}
