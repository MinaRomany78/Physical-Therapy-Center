using PTCenter.Api;
using PTCenter.Application;
using PTCenter.Infrastructure;
using Scalar.AspNetCore;
using PTCenter.Api.Realtime;
using PTCenter.Api.Controllers;
using PTCenter.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSignalR();
builder.Services.AddSingleton<ClinicConnections>();
builder.Services.AddSingleton<ClinicChangeDispatcher>();
builder.Services.AddSingleton<ICommittedClinicChangeSink>(services => services.GetRequiredService<ClinicChangeDispatcher>());
builder.Services.AddHostedService(services => services.GetRequiredService<ClinicChangeDispatcher>());
builder.Services.AddHostedService<InboxDeliveryWorker>();
builder.Services.AddScoped<NotificationTargets>();
// Browser WebSocket and SSE clients use a query-string bearer token on this endpoint.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

// Add services to the container.
builder.Services
    .AddApiExtensions(builder.Configuration)
    .AddApplicationExtensions(builder.Configuration)
    .AddInfrastructureExtensions(builder.Configuration);

builder.Services
    .AddControllers(options => options.Filters.Add<PTCenter.Api.Authorization.DoctorClinicalScopeFilter>())
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new PTCenter.Api.Converters.UtcDateTimeConverter());
        options.JsonSerializerOptions.Converters.Add(
            new System.Text.Json.Serialization.JsonStringEnumConverter()
        );
    });
builder.Services.AddOpenApi();
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, PTCenter.Api.Authorization.ClinicalAuthorizationResultHandler>();

var app = builder.Build();


// OpenAPI + Scalar
app.MapOpenApi();

app.MapScalarApiReference(options =>
{
    options
        .WithTitle("PT Center API");
});


app.UseHttpsRedirection();

// CORS
app.UseCors("MyPolicy");

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<ClinicChangesHub>("/api/realtime", options => options.CloseOnAuthenticationExpiration = true);

app.Run();

public partial class Program { }
