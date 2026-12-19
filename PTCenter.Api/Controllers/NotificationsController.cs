using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PTCenter.Api.Authorization;
using PTCenter.Domain.Entities;
using PTCenter.Infrastructure.Persistence;

namespace PTCenter.Api.Controllers;

[ApiController, Route("api/notifications"), Authorize(Roles = ReceptionPermissions.StaffRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class NotificationsController(ApplicationDbContext db, NotificationTargets targets) : ControllerBase
{
    private IQueryable<InboxNotification> Owned()
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var audiences = NotificationAccess.Audiences(User);
        return db.InboxNotifications.Where(n => n.RecipientId == actor && audiences.Contains(n.Audience));
    }

    [HttpGet("badge")]
    public async Task<InboxBadge> Badge(CancellationToken ct) => await BadgeAsync(Owned(), ct);

    [HttpGet]
    public async Task<ActionResult<InboxPage>> List(bool unread = false, string? category = null,
        [FromQuery, Range(1, 50)] int limit = 20, [FromQuery, Range(1, long.MaxValue)] long? before = null,
        CancellationToken ct = default)
    {
        var owned = Owned();
        var badge = await BadgeAsync(owned, ct);
        var query = owned.Where(n => n.Id <= badge.Through && (!unread || n.ReadAt == null));
        if (category is not null)
        {
            if (!NotificationAccess.Categories.TryGetValue(category, out var kinds)) return BadRequest();
            query = query.Where(n => kinds.Contains(n.Kind));
        }
        var total = await query.CountAsync(ct);
        if (before is long cursor) query = query.Where(n => n.Id < cursor);
        var rows = await query.OrderByDescending(n => n.Id).Select(n =>
            new InboxRow(n.Id, n.Kind, n.CreatedAt, n.ReadAt, n.ItemCount, n.Amount)).Take(limit + 1).ToListAsync(ct);
        return new InboxPage(rows.Take(limit).ToArray(), rows.Count > limit ? rows[limit - 1].Id : null, total, badge);
    }

    [HttpGet("{id:long}/target")]
    public async Task<ActionResult<InboxTarget>> Target(long id, CancellationToken ct)
    {
        var item = await Owned().AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, ct);
        if (item is null) return NotFound();
        var target = await targets.ResolveAsync(item, ct);
        return target is null ? NotFound() : Ok(target);
    }

    [HttpPut("{id:long}/read")]
    public async Task<ActionResult<InboxBadge>> Read(long id, CancellationToken ct)
    {
        var owned = Owned();
        var item = owned.Where(n => n.Id == id);
        if (!await item.AnyAsync(ct)) return NotFound();
        await ReadAsync(item, ct);
        return await BadgeAsync(owned, ct);
    }

    [HttpPut("read-all")]
    public async Task<InboxBadge> ReadAll(ReadInboxSnapshot snapshot, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var owned = Owned();
        var current = await BadgeAsync(owned, ct);
        var through = Math.Min(snapshot.Through, current.Through);
        await ReadAsync(owned.Where(n => n.Id <= through), ct);
        var badge = await BadgeAsync(owned, ct);
        await transaction.CommitAsync(ct);
        return badge;
    }

    private static async Task<InboxBadge> BadgeAsync(IQueryable<InboxNotification> query, CancellationToken ct) =>
        await query.GroupBy(_ => 1).Select(rows => new InboxBadge(rows.Count(n => n.ReadAt == null), rows.Max(n => n.Id)))
            .SingleOrDefaultAsync(ct) ?? new(0, 0);

    private static Task<int> ReadAsync(IQueryable<InboxNotification> query, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return query.Where(n => n.ReadAt == null).ExecuteUpdateAsync(set => set
            .SetProperty(n => n.ReadAt, now)
            .SetProperty(n => n.DeliverAfter, now)
            .SetProperty(n => n.DeliveryAttempts, 0)
            .SetProperty(n => n.DeliveryVersion, n => n.DeliveryVersion + 1), ct);
    }
}

public sealed record InboxBadge(int Unread, long Through);
public sealed record InboxRow(long Id,
    [property: JsonConverter(typeof(JsonStringEnumConverter<InboxKind>))] InboxKind Kind,
    DateTime CreatedAt, DateTime? ReadAt, int ItemCount, decimal? Amount);
public sealed record InboxPage(InboxRow[] Items, long? NextBefore, int Total, InboxBadge Badge);
public sealed record ReadInboxSnapshot([Range(0, long.MaxValue)] long Through);

internal static class NotificationAccess
{
    internal static readonly string[] FinanceRoles = ReceptionPermissions.Administration.Split(',');
    private static readonly string[] StaffRoles = ["Receptionist", "Senior", "Doctor"];
    internal static string[] Audiences(ClaimsPrincipal user) =>
        StaffRoles.Where(user.IsInRole).Concat(FinanceRoles.Any(user.IsInRole) ? ["Finance"] : Array.Empty<string>()).ToArray();

    internal static readonly IReadOnlyDictionary<string, InboxKind[]> Categories = new Dictionary<string, InboxKind[]>
    {
        ["appointments"] = [InboxKind.AssessmentArrived, InboxKind.TreatmentArrived, InboxKind.AppointmentBooked,
            InboxKind.AppointmentChanged, InboxKind.AppointmentCancelled, InboxKind.AppointmentNoShow,
            InboxKind.AbsenceAttention, InboxKind.CoverageConfirmed],
        ["clinical"] = [InboxKind.PlanReady, InboxKind.ReviewRequested, InboxKind.ReviewCompleted, InboxKind.ReviewCancelled,
            InboxKind.AssessmentClosureRequired],
        ["finance"] = [InboxKind.ClaimsSubmitted, InboxKind.ClaimSubmitted, InboxKind.ChequeRecorded, InboxKind.InsurerSettlement]
    };
}
