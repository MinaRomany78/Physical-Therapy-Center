using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PTCenter.Domain.Entities;
using PTCenter.Application.Interfaces;
using PTCenter.Infrastructure.Persistence;
using PTCenter.Infrastructure.Services;
using System.Collections.Concurrent;
using System.Xml.Linq;

namespace PTCenter.Demo;

public sealed class DemoClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
public sealed class DemoUsernames : IPatientUsernameGenerator
{
    public string? Requested { get; set; }
    public string Next() => Requested ?? new PatientUsernameGenerator().Next();
}
public sealed class DemoHost(DemoOptions options, DemoSecrets secrets) : WebApplicationFactory<global::Program>
{
    public DemoClock Clock { get; } = new(options.Now);
    public DemoUsernames Usernames { get; } = new();
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseContentRoot(Path.Combine(options.Repository, "PTCenter.Api"));
        var webRoot = Path.Combine(options.DataRoot, "webroot"); Directory.CreateDirectory(webRoot);
        builder.UseWebRoot(webRoot);
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureAppConfiguration((_, config) =>
        {
            // Do not inherit SQL/SMTP secrets, connection environment overrides or production JWT settings.
            config.Sources.Clear();
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Demo provider is replaced before resolution",
                ["Jwt:Issuer"] = "ptcenter-isolated-demo", ["Jwt:Audience"] = "ptcenter-isolated-demo",
                ["Jwt:Key"] = secrets.JwtKey, ["Jwt:ExpiryYears"] = "1",
                ["Email:Host"] = "", ["Logging:LogLevel:Default"] = "Warning"
            });
        });
        builder.ConfigureServices(services =>
        {
            services.Configure<KeyManagementOptions>(o => o.XmlRepository = new LocalKeys());
            foreach (var worker in services.Where(d => d.ServiceType == typeof(IHostedService) &&
                d.ImplementationType?.FullName == "PTCenter.Api.Realtime.InboxDeliveryWorker").ToArray()) services.Remove(worker);
            services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(Clock);
            services.RemoveAll<IPatientUsernameGenerator>(); services.AddSingleton<IPatientUsernameGenerator>(Usernames);
            services.RemoveAll<IEmailSender>(); services.AddTransient<IEmailSender, NoExternalEmail>();
            services.RemoveAll<ApplicationDbContext>(); services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
            services.AddDbContext<ApplicationDbContext>((_, db) => db.UseSqlite(new SqliteConnectionStringBuilder
                { DataSource = options.DatabasePath, ForeignKeys = true, Pooling = false, DefaultTimeout = 30 }.ToString())
                .AddInterceptors(new DemoTimeline(Clock)));
        });
    }
    private sealed class LocalKeys : IXmlRepository
    {
        private readonly ConcurrentQueue<XElement> keys = new();
        public IReadOnlyCollection<XElement> GetAllElements() => keys.ToArray();
        public void StoreElement(XElement element, string friendlyName) => keys.Enqueue(new XElement(element));
    }
    private sealed class NoExternalEmail : IEmailSender
    {
        public Task<bool> SendEmailAsync(string email, string subject, string htmlMessage) => Task.FromResult(false);
    }
}

// Seed-local historical clock adapter. No production service, money calculation, or permission is replaced.
// Several legacy write paths use DateTime.UtcNow instead of their injectable business clock.
public sealed class DemoTimeline(DemoClock clock) : SaveChangesInterceptor
{
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var entry in eventData.Context!.ChangeTracker.Entries().ToArray())
        {
            if (entry.Entity is BaseEntity entity)
            {
                if (entry.State == EntityState.Added) entity.CreatedAt = now;
                if (entry.State == EntityState.Modified) entity.UpdatedAt = now;
            }
            if (entry.State == EntityState.Added && entry.Entity is Payment payment) payment.PaymentDate = now;
            if (entry.State == EntityState.Added && entry.Entity is InsuranceClaim claim) claim.SubmittedAt = now;
            if (entry.Entity is Assessment assessment && (entry.State == EntityState.Added || entry.Property(nameof(Assessment.CompletedAt)).IsModified))
            {
                assessment.AssessmentDate = now;
                if (assessment.CompletedAt != null) assessment.CompletedAt = now;
            }
            if (entry.Entity is Invoice invoice && invoice.DeliveredAt != null && entry.Property(nameof(Invoice.DeliveredAt)).IsModified) invoice.DeliveredAt = now;
            if (entry.Entity is InboxNotification inbox && entry.State == EntityState.Added) { inbox.CreatedAt = now; inbox.DeliverAfter = null; }
            if (entry.Entity is ReassessmentRequest review)
            {
                if (entry.State == EntityState.Added) review.RequestedAt = now;
                if (entry.Property(nameof(ReassessmentRequest.ReviewStartedAt)).IsModified && review.ReviewStartedAt != null) review.ReviewStartedAt = now;
                if (entry.Property(nameof(ReassessmentRequest.ResolvedAt)).IsModified && review.ResolvedAt != null) review.ResolvedAt = now;
            }
        }
        return ValueTask.FromResult(result);
    }
}
