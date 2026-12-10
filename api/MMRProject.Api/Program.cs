using System.Globalization;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using MMRProject.Api.Auth;
using MMRProject.Api.Authorization.V3;
using MMRProject.Api.BackgroundServices;
using MMRProject.Api.Data;
using MMRProject.Api.Data.Entities.V3;
using MMRProject.Api.Exceptions;
using MMRProject.Api.Extensions;
using MMRProject.Api.MMRCalculationApi;
using MMRProject.Api.RateLimiting;
using MMRProject.Api.Services.V3;
using MMRProject.Api.UserContext;

var builder = WebApplication.CreateBuilder(args);

// Kestrel binds only Endpoints/Certificates from config on its own; bind Limits too (e.g. the long
// KeepAliveTimeout that keeps the table devices' connections warm, see docs/hardware-api.md).
builder.WebHost.ConfigureKestrel(o => builder.Configuration.GetSection("Kestrel:Limits").Bind(o.Limits));

builder.AddObservability();

// Add services to the container.
builder.Services.AddDbContextPool<ApiDbContext>(opt =>
    opt.UseNpgsql(
        builder.Configuration.GetConnectionString("ApiDbContext"),
        o => o.SetPostgresVersion(13, 0)
    )
);

builder.AddAuth();

builder.Services.AddMemoryCache();

builder.Services.AddHttpLogging(o =>
{
    o.LoggingFields = HttpLoggingFields.RequestMethod
                      | HttpLoggingFields.RequestPath
                      | HttpLoggingFields.RequestQuery
                      | HttpLoggingFields.ResponseStatusCode
                      | HttpLoggingFields.Duration;
    o.CombineLogs = true;
});

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(V3AuthorizationPolicies.RequireOrgOwner, policy =>
        policy.Requirements.Add(new OrganizationRoleRequirement(OrganizationRole.Owner)));
    options.AddPolicy(V3AuthorizationPolicies.RequireOrgModerator, policy =>
        policy.Requirements.Add(new OrganizationRoleRequirement(OrganizationRole.Moderator)));
    options.AddPolicy(V3AuthorizationPolicies.RequireOrgMember, policy =>
        policy.Requirements.Add(new OrganizationRoleRequirement(OrganizationRole.Member)));
    options.AddPolicy(V3AuthorizationPolicies.RequireLeagueAccess, policy =>
        policy.Requirements.Add(new LeagueAccessRequirement()));
    options.AddPolicy(V3AuthorizationPolicies.RequirePatWrite, policy =>
        policy.Requirements.Add(new PatScopeRequirement(PatScopes.Write)));
    options.AddPolicy(V3AuthorizationPolicies.DenyPatAuthentication, policy =>
        policy.Requirements.Add(new DenyPatAuthenticationRequirement()));
    options.AddPolicy(V3AuthorizationPolicies.RequireDevice, policy =>
        policy.AddAuthenticationSchemes(DeviceAuthenticationHandler.SchemeName)
            .RequireClaim(DeviceAuthenticationHandler.DevicePkClaim));
});

builder.Services.AddSingleton<IAuthorizationHandler, OrganizationRoleAuthorizationHandler>();
builder.Services.AddSingleton<IAuthorizationHandler, LeagueAccessAuthorizationHandler>();
builder.Services.AddSingleton<IAuthorizationHandler, PatAuthorizationHandler>();
builder.Services.AddSingleton<IAuthorizationHandler, DenyPatAuthenticationHandler>();
builder.Services.AddHttpContextAccessor();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, _) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter =
                ((int)retryAfter.TotalSeconds).ToString(NumberFormatInfo.InvariantInfo);
        }

        return ValueTask.CompletedTask;
    };

    // Partition per user so one caller can't exhaust another's budget. The
    // invite endpoints require authentication, so a user id is normally
    // present; fall back to IP only as a safety net.
    options.AddPolicy(RateLimitPolicies.InviteLookup, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.User.GetUserId()
                ?? httpContext.Connection.RemoteIpAddress?.ToString()
                ?? "anonymous",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
            }));

    options.AddPolicy(RateLimitPolicies.ClaimRequestCreate, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.User.GetUserId()
                ?? httpContext.Connection.RemoteIpAddress?.ToString()
                ?? "anonymous",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromHours(1),
            }));
});

builder.Services.AddUserContextResolver();

builder.Services.AddScoped<IV3UserService, V3UserService>();
builder.Services.AddScoped<ISessionService, SessionService>();
builder.Services.AddScoped<IOrganizationService, OrganizationService>();
builder.Services.AddScoped<ILeagueService, LeagueService>();
builder.Services.AddScoped<ILeaguePlayerService, LeaguePlayerService>();
builder.Services.AddScoped<IV3SeasonService, V3SeasonService>();
builder.Services.AddScoped<IV3MatchesService, V3MatchesService>();
builder.Services.AddScoped<IV3LeaderboardService, V3LeaderboardService>();
builder.Services.AddScoped<IV3RatingHistoryService, V3RatingHistoryService>();
builder.Services.AddScoped<IPlacementService, PlacementService>();
builder.Services.AddScoped<IV3StatisticsService, V3StatisticsService>();
builder.Services.AddScoped<IV3MatchMakingService, V3MatchMakingService>();
builder.Services.AddScoped<IV3PendingMatchCoordinator, V3PendingMatchCoordinator>();
builder.Services.AddScoped<IV3PersonalAccessTokenService, V3PersonalAccessTokenService>();
builder.Services.AddScoped<IV3MatchFlagService, V3MatchFlagService>();
builder.Services.AddScoped<IInviteLinkService, InviteLinkService>();
builder.Services.AddScoped<IMembershipClaimService, MembershipClaimService>();
builder.Services.AddScoped<ITableMatchService, TableMatchService>();
builder.Services.AddScoped<IHardwareAdminService, HardwareAdminService>();
builder.Services.AddScoped<ITableStatsService, TableStatsService>();
builder.Services.AddScoped<ICardService, CardService>();
builder.Services.AddSingleton<CardUidHasher>();
builder.Services.AddSingleton<TableStateNotifier>();

builder.Services.AddHostedService<V3MatchMakingBackgroundService>();
builder.Services.AddHostedService<TableMatchTimeoutBackgroundService>();
builder.Services.AddHostedService<TableAutoSubmitBackgroundService>();

// External APIs
builder.Services.AddHttpClient<IMMRCalculationApiClient, MMRCalculationApiClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["MMRCalculationAPI:BaseUrl"]!);
    client.DefaultRequestHeaders.Add("X-API-KEY", builder.Configuration["MMRCalculationAPI:ApiKey"]);
});

builder.Services
    .AddControllers()
    .AddJsonOptions(options => { options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()); });
builder.Services.AddExceptionHandler<HttpExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks()
    // Readiness only: confirms the database is reachable. Tagged so the liveness
    // probe can exclude it.
    .AddDbContextCheck<ApiDbContext>("database", tags: ["ready"]);
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v3", new OpenApiInfo { Title = "MMR Project API v3", Version = "v3" });
    options.CustomOperationIds(api =>
    {
        if (api.ActionDescriptor is ControllerActionDescriptor actionDescriptor)
        {
            return $"{actionDescriptor.ControllerName}_{actionDescriptor.ActionName}";
        }

        return null;
    });
});

var app = builder.Build();

// Fail fast on a malformed card key; without one, card scans are unavailable.
if (!app.Services.GetRequiredService<CardUidHasher>().IsConfigured)
{
    app.Logger.LogWarning("{Key} is not set: scoreboard card scans are unavailable", CardUidHasher.ConfigKey);
}

app.UseHttpLogging();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v3/swagger.json", "MMR Project API v3");
});

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

// After auth so the limiter can partition on the authenticated user.
app.UseRateLimiter();

// Liveness: 200 while the process is up, with no dependency checks — so a
// transient dependency blip never trips a container/pod restart.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });

// Readiness: 200 only when the app can also reach its dependencies (the DB).
// Gate traffic and dependent-service startup on this, not /health.
app.MapHealthChecks("/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
});

app.MapControllers().RequireAuthorization();

using (var scope = app.Services.CreateScope())
{
    var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
    if (configuration.GetValue<bool>("Migration:Enabled"))
    {
        var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        db.Database.Migrate();
    }
}

app.Run();

public partial class Program;
