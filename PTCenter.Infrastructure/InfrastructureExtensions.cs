using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using PTCenter.Application.Interfaces;
using PTCenter.Application.Services;
using PTCenter.Domain.Entities;
using PTCenter.Infrastructure.Options;
using PTCenter.Infrastructure.Persistence;
using PTCenter.Infrastructure.Services;
using System.Security.Claims;
using System.Text;
using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace PTCenter.Infrastructure;

public static class InfrastructureExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddInfrastructureExtensions(IConfiguration configuration)
        {

            services
                .AddServices()
                .AddAuthConfig(configuration)
                .AddDataBaseConfiguration(configuration);
            
            return services;
        }

        private IServiceCollection AddServices()
        {
            services.AddHttpContextAccessor();
            services.AddScoped<IUserService, UserService>();
            services.AddScoped<IPatientService, PatientService>();
            services.AddSingleton<IPatientUsernameGenerator, PatientUsernameGenerator>();
            services.AddScoped<IInsuranceCompanyService, InsuranceCompanyService>();
            services.AddScoped<IInsuranceDocumentService, InsuranceDocumentService>();
            services.AddScoped<ITreatmentPlanService, TreatmentPlanService>();
            services.AddScoped<ITreatmentPlanSessionService, TreatmentPlanSessionService>();
            services.AddScoped<IAssessmentService, AssessmentService>();
            services.AddScoped<IAppointmentService, AppointmentService>();
            services.AddScoped<BookingService>();
            services.AddScoped<DoctorWorkspaceService>();
            services.AddScoped<ReassessmentService>();
            services.AddScoped<IReceptionistService, ReceptionistService>();
            services.AddScoped<IBillingService, BillingService>();
            services.AddScoped<IRoomService, RoomService>();
            return services;
        }

        private IServiceCollection AddDataBaseConfiguration(IConfiguration configuration)
        {
            services.AddSingleton<ClinicTransactionObserver>();
            services.AddSingleton<ClinicSaveObserver>();
            services.AddDbContext<ApplicationDbContext>((provider, options) =>
            {
                options.UseSqlServer(configuration.GetConnectionString("DefaultConnection"));
                if (provider.GetService<ICommittedClinicChangeSink>() is not null)
                    options.AddInterceptors(provider.GetRequiredService<ClinicSaveObserver>(), provider.GetRequiredService<ClinicTransactionObserver>());
            });
            
            return services;
        }
        
        private IServiceCollection AddAuthConfig(IConfiguration configuration)
        {
            services.AddIdentity<ApplicationUser, IdentityRole>()
                .AddEntityFrameworkStores<ApplicationDbContext>()
                .AddDefaultTokenProviders();

            services.AddScoped<IAuthService, AuthService>();
            services.AddSingleton<IJwtProvider, JwtProvider>();
            services.AddTransient<IEmailSender, EmailSender>();
            

            services.AddOptions<JwtOptions>()
                .BindConfiguration(JwtOptions.SectionName)
                .ValidateDataAnnotations()
                .ValidateOnStart();

            services.AddAuthentication(options =>
                {
                    // For [Authorize] know That We Use Bearer
                    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                })
                .AddJwtBearer(o =>
                {
                    o.Events = new JwtBearerEvents { OnMessageReceived = message => {
                        if (message.HttpContext.Request.Path.Equals("/api/realtime") &&
                            message.HttpContext.Request.Query.TryGetValue("access_token", out var token) && token.Count == 1)
                            message.Token = token[0];
                        return Task.CompletedTask;
                    }, OnTokenValidated = async validation => {
                        var db = validation.HttpContext.RequestServices.GetRequiredService<ApplicationDbContext>();
                        var id = validation.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id);
                        if (user == null || !user.IsActive) { validation.Fail("Account is inactive."); return; }
                        var current = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id where ur.UserId == id select r.Name!).ToListAsync();
                        var issued = validation.Principal!.FindAll(ClaimTypes.Role).Select(c => c.Value).ToHashSet();
                        if (!issued.SetEquals(current)) validation.Fail("Roles changed. Sign in again.");
                    }, OnAuthenticationFailed = failure => {
                        if (failure.Exception is DbException or TimeoutException)
                        {
                            // A database outage cannot prove active identity/current roles. Keep access closed
                            // without treating an unverified account as invalid or exposing provider details.
                            failure.HttpContext.Items["IdentityStoreUnavailable"] = true;
                            failure.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                                .CreateLogger("IdentityStore").LogError(failure.Exception, "Identity verification is temporarily unavailable");
                            failure.NoResult();
                        }
                        return Task.CompletedTask;
                    }, OnChallenge = async challenge => {
                        if (challenge.HttpContext.Items.ContainsKey("IdentityStoreUnavailable"))
                        {
                            challenge.HandleResponse();
                            await Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                                title: "Authentication.Unavailable",
                                detail: "Account verification is temporarily unavailable. Retry when service is restored.")
                                .ExecuteAsync(challenge.HttpContext);
                        }
                    }};
                    o.SaveToken = true;
                });
            // Resolve final configuration at options creation, including user secrets, environment and test-host overrides.
            services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).Configure<IOptions<JwtOptions>>((o, settings) =>
                {
                    var jwtSettings = settings.Value;
                    o.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuerSigningKey = true,
                        IssuerSigningKey = new SymmetricSecurityKey(
                            Encoding.UTF8.GetBytes(jwtSettings.Key)
                        ),

                        ValidateIssuer = true,
                        ValidIssuer = jwtSettings.Issuer,

                        ValidateAudience = true,
                        ValidAudience = jwtSettings.Audience,

                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.Zero,

                        RoleClaimType = ClaimTypes.Role
                    };


                });


            services.Configure<IdentityOptions>(options =>
            {
                options.Password.RequiredLength = 8;
                options.SignIn.RequireConfirmedEmail = false;
                options.User.RequireUniqueEmail = false;
            });

            return services;
        }
    }
}
