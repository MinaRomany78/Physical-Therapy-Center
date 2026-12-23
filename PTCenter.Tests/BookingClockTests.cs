using Microsoft.EntityFrameworkCore;
using Xunit;
namespace PTCenter.Tests;
public sealed partial class BookingDatabaseTests
{
    [Fact]
    public async Task Availability_uses_injected_clinic_clock_for_historical_replay_and_past_rejection()
    {
        var request = Assessment();
        var historical = new DateTimeOffset(2020, 2, 3, 10, 0, 0, TimeSpan.Zero);
        request.StartsAt = [historical];
        clinicClock.Now = historical.AddHours(-1);
        var allowed = await service.PreviewAsync(request);
        Assert.True(allowed.CanSave, string.Join(',', allowed.Errors.Concat(allowed.Appointments.SelectMany(a => a.Conflicts))));
        clinicClock.Now = historical.AddMinutes(1);
        var rejected = await service.PreviewAsync(request);
        Assert.Contains("TimeInPast", rejected.Appointments.Single().Conflicts);
        Assert.Empty(await db.Appointments.ToListAsync());
    }
}
