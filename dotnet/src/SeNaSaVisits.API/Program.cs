using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using SeNaSaVisits.API.Middleware;
using SeNaSaVisits.API.Security;
using SeNaSaVisits.API.DTOs;
using SeNaSaVisits.API.Health;
using SeNaSaVisits.API.OpenApi;
using Microsoft.OpenApi;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Services;
using SeNaSaVisits.Infrastructure.Configuration;
using SeNaSaVisits.Infrastructure.Extensions;
using SeNaSaVisits.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

var jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
jwtOptions.Validate();
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
ValidateCorsOrigins(allowedOrigins);

builder.Services.AddSeNaSaInfrastructure(builder.Configuration);
builder.Services.AddHealthChecks()
    .AddCheck<SqlDatabaseHealthCheck>(DatabaseHealthEndpoint.CheckName, timeout: TimeSpan.FromSeconds(5));
builder.Services.AddCors(options => options.AddPolicy("FrontendOrigins", policy =>
{
    if (allowedOrigins.Length == 0) return;
    policy.WithOrigins(allowedOrigins)
        .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
        .WithHeaders("Authorization", "Content-Type");
}));
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<BranchConfigurationService>();
builder.Services.AddScoped<IBranchConfigurationStore, SqlBranchConfigurationStore>();
builder.Services.AddHostedService<SeNaSaVisits.API.AutomaticCheckoutWorker>();
builder.Services.AddScoped<AuditQueryService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<INotificationFeed, SqlNotificationFeed>();
builder.Services.AddScoped<AuthenticationService>();
builder.Services.AddScoped<BranchAccessService>();
builder.Services.AddScoped<PermissionService>();
builder.Services.AddScoped<IPermissionEvaluator>(provider => provider.GetRequiredService<PermissionService>());
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<UserManagementService>();
builder.Services.AddScoped<VisitorManagementService>();
builder.Services.AddScoped<VisitorManagementService>();
builder.Services.AddScoped<VisitManagementService>();
builder.Services.AddScoped<DashboardService>();
builder.Services.AddScoped<VisitReportService>();
builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(options =>
        options.InvalidModelStateResponseFactory = context =>
            new UnprocessableEntityObjectResult(new { detail = "Request validation failed." }))
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SchemaFilter<VisitRequestSchemaFilter>();
    options.AddSecurityDefinition(BearerSecurityDocumentFilter.SchemeId, new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT"
    });
    options.DocumentFilter<BearerSecurityDocumentFilter>();
});
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SecretKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            NameClaimType = "sub"
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                var type = context.Principal?.FindFirst("type")?.Value;
                var subject = context.Principal?.FindFirst("sub")?.Value;
                if (!string.Equals(type, "access", StringComparison.Ordinal) ||
                    !long.TryParse(subject, out var userId) || userId <= 0)
                    context.Fail("Invalid access token claims.");
                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddAuthorization();

var app = builder.Build();

app.UseRouting();
app.UseCors("FrontendOrigins");
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseMiddleware<ActiveUserMiddleware>();
app.UseAuthorization();
app.MapControllers();
// The public probe must report its own status even if a bearer token is sent while SQL is down.
app.MapGet("/api/health/db", DatabaseHealthEndpoint.GetAsync)
    .AllowAnonymous()
    .Produces<DatabaseHealthResponse>(StatusCodes.Status200OK)
    .Produces<DatabaseHealthResponse>(StatusCodes.Status503ServiceUnavailable)
    .ShortCircuit();

app.Run();

static void ValidateCorsOrigins(IEnumerable<string> origins)
{
    foreach (var origin in origins)
    {
        if (string.IsNullOrWhiteSpace(origin) || origin.Contains('*', StringComparison.Ordinal) ||
            !Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException("Cors:AllowedOrigins contains an invalid origin.");
    }
}

public partial class Program;
