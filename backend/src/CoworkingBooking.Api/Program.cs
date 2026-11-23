using System.Text.Json.Serialization;
using CoworkingBooking.Api;
using CoworkingBooking.Api.Data;
using CoworkingBooking.Api.Models;
using CoworkingBooking.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Prometheus;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// --- Configuration (tout vient de appsettings.*.json ou des variables d'environnement) ---
var connectionString = config.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("ConnectionStrings__Default n'est pas configurée.");

var jwt = config.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
if (jwt.Key.Length < 32)
    throw new InvalidOperationException("Jwt__Key doit être configurée et contenir au moins 32 caractères.");
builder.Services.Configure<JwtOptions>(config.GetSection("Jwt"));

var frontendUrls = (config["Frontend:Url"] ?? "http://localhost:5173")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

// --- Logs (Serilog) ---
// En conteneur : une ligne JSON par événement sur la sortie standard. Alloy la lit dans les logs du pod
// et l'envoie à Loki, où l'on filtre sur les propriétés ({Code}, {Space}...) : {app="backend"} | json | Code="CW-7K3P9".
// En développement (dotnet run) : texte lisible. Forcer un format avec Logging__Json=true ou false.
var jsonLogs = config.GetValue("Logging:Json", !builder.Environment.IsDevelopment());
builder.Services.AddSerilog(logger =>
{
    logger.MinimumLevel.Information()
        .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
        .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
        .Enrich.FromLogContext();
    if (jsonLogs)
        logger.WriteTo.Console(new RenderedCompactJsonFormatter());
    else
        logger.WriteTo.Console();
});

// --- Base de données ---
builder.Services.AddDbContext<AppDbContext>(options => options
    .UseNpgsql(connectionString)
    .UseSnakeCaseNamingConvention());

// --- Services métier ---
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PricingService>();
builder.Services.AddSingleton<IBookingCodeGenerator, BookingCodeGenerator>();
builder.Services.AddSingleton<IPasswordHasher<AdminUser>, PasswordHasher<AdminUser>>();
builder.Services.AddScoped<AvailabilityService>();
builder.Services.AddScoped<BookingService>();
builder.Services.AddScoped<FrontDeskService>();
builder.Services.AddScoped<SubscriptionService>();
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<ContactService>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<NoShowService>();
builder.Services.AddScoped<BusinessMetricsService>();
builder.Services.AddHostedService<NoShowBackgroundService>();

// --- API ---
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .ConfigureApiBehaviorOptions(o => o.InvalidModelStateResponseFactory = context =>
    {
        var problem = new ValidationProblemDetails(context.ModelState)
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "Certaines informations sont invalides."
        };
        return new BadRequestObjectResult(problem);
    });
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ProblemDetailsExceptionHandler>();

builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(frontendUrls)
    .AllowAnyHeader()
    .AllowAnyMethod()));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o => o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = jwt.Issuer,
        ValidAudience = jwt.Audience,
        IssuerSigningKey = jwt.SigningKey(),
        ClockSkew = TimeSpan.FromMinutes(1)
    });
builder.Services.AddAuthorization();

// /health : le processus répond (liveness). /ready : la base PostgreSQL est joignable (readiness Kubernetes).
// ForwardToPrometheus : le résultat des checks devient aussi une métrique,
// aspnetcore_healthcheck_status{name="postgresql"} (1 = OK, 0 = KO), utilisée par l'alerte "base indisponible".
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>("postgresql", tags: ["ready"])
    .ForwardToPrometheus();

// Métriques Prometheus : on garde celles du processus (CPU, mémoire, GC) et on coupe
// les EventCounters et Meters .NET, qui doubleraient les métriques HTTP et chargeraient Prometheus.
Metrics.SuppressDefaultMetrics(new SuppressDefaultMetricOptions
{
    SuppressEventCounters = true,
    SuppressMeters = true
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo { Title = "Coworking Booking API", Version = "v1" });
    o.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, "CoworkingBooking.Api.xml"));
    o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Jeton obtenu avec POST /api/auth/login"
    });
    o.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
});

var app = builder.Build();

// --- Démarrage : migrations (si activées) puis compte gestionnaire ---
if (config.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}
await AdminSeeder.EnsureAdminAsync(app.Services);
BusinessMetricsService.Register(app.Services);

// --- Pipeline HTTP ---
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment() || config.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Métriques HTTP (http_requests_received_total, http_request_duration_seconds) sur les appels /api seulement :
// les sondes /health et /ready, appelées toutes les 5 s par Kubernetes, fausseraient req/s et latence.
app.UseWhen(context => context.Request.Path.StartsWithSegments("/api"), api => api.UseHttpMetrics());

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
// /metrics : lu par Prometheus toutes les 15 s. Non exposé à l'extérieur : Nginx ne relaie que /api.
app.MapMetrics();

app.Run();

// Rend la classe Program visible pour d'éventuels tests d'intégration.
public partial class Program;
