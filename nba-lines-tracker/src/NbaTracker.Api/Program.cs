using System.Text;
using DotNetEnv;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using NbaTracker.Api.Endpoints;
using NbaTracker.Api.Services;
using NbaTracker.Data;
using NbaTracker.Data.Entities;

// Load .env if present (local dev outside Docker). In Docker, real env vars
// already exist and take precedence — Load is a no-op when the file is absent.
Env.TraversePath().Load();

var builder = WebApplication.CreateBuilder(args);

// DbContext — shared NbaTracker.Data library; migrations live there
builder.Services.AddDbContext<NbaTrackerDbContext>(options =>
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("Default"),
        x => x.MigrationsAssembly("NbaTracker.Data")));

// TokenService — scoped to match DbContext lifetime
builder.Services.AddScoped<TokenService>();

// AiPreviewService — scoped to match DbContext lifetime
builder.Services.AddScoped<AiPreviewService>();

// EmailService — sends password-reset emails
builder.Services.AddScoped<EmailService>();

// Records Hot Bets picks every few hours so the accuracy tracker keeps collecting data
// even when nobody has the app open
builder.Services.AddHostedService<PredictionSnapshotService>();

// JWT bearer authentication
// ASP.NET Core maps env var JWT__Secret -> config key JWT:Secret via __ separator
var jwtSecret = builder.Configuration["JWT:Secret"]
    ?? throw new InvalidOperationException("JWT__Secret env var must be configured");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = "nbatracker-api",
            ValidateAudience = true,
            ValidAudience = "nbatracker-client",
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,            // no 5-minute leeway — 15 min means 15 min
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret))
        };
    });

// Authorization — AdminOnly policy requires ClaimTypes.Role == "Admin"
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("AdminOnly", policy => policy.RequireRole("Admin"));

// CORS — WithOrigins required when AllowCredentials is set (AllowAnyOrigin + credentials is a runtime error)
builder.Services.AddCors(options =>
{
    options.AddPolicy("FrontendDev", policy =>
        policy.WithOrigins("http://localhost:3000", "http://localhost:5173")
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials());
});

builder.Services.AddOpenApi();

var app = builder.Build();

// Apply migrations on every startup, in every environment — this app has no separate
// migration step in CI/CD, so the API container applying its own pending migrations on
// boot is the only thing that ever rolls schema changes out to the production database.
try
{
    using var migrationScope = app.Services.CreateScope();
    var migrationDb = migrationScope.ServiceProvider.GetRequiredService<NbaTrackerDbContext>();
    await migrationDb.Database.MigrateAsync();
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "Migration error at startup");
}

// Seed admin in development
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    try
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NbaTrackerDbContext>();

        // Seed admin user from env vars — safe to run every startup (AnyAsync guard)
        // ASP.NET Core maps env var Seed__AdminEmail -> config key Seed:AdminEmail via __ separator
        var adminEmail = app.Configuration["Seed:AdminEmail"];
        var adminPassword = app.Configuration["Seed:AdminPassword"];

        if (adminEmail is not null && adminPassword is not null
            && !await db.Users.AnyAsync(u => u.Email == adminEmail))
        {
            db.Users.Add(new User
            {
                Email = adminEmail,
                Username = adminEmail,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(adminPassword),
                IsAdmin = true,
                IsApproved = true,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            app.Logger.LogInformation("Seeded admin user: {Email}", adminEmail);
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Migration/seed error at startup");
    }
}

// Middleware order is required when CORS is present: UseCors -> UseAuthentication -> UseAuthorization
app.UseCors("FrontendDev");
app.UseAuthentication();
app.UseAuthorization();

// Routes
app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));

var api = app.MapGroup("/api");

// Auth endpoints — public (no RequireAuthorization on the group)
AuthEndpoints.Map(api.MapGroup("/auth"));

// Admin endpoints — AdminOnly policy gates the entire group
AdminEndpoints.Map(api.MapGroup("/admin").RequireAuthorization("AdminOnly"));

// Team endpoints — sport-scoped, any authenticated user (not admin-restricted)
TeamEndpoints.Map(api.MapGroup("/{sport}/teams").RequireAuthorization());

// Game endpoints — sport-scoped, any authenticated user
GameEndpoints.Map(api.MapGroup("/{sport}/games").RequireAuthorization());

// Player leaderboard endpoints — sport-scoped, any authenticated user
PlayerEndpoints.Map(api.MapGroup("/{sport}/leaderboards").RequireAuthorization());

// Player card endpoint — sport-scoped, any authenticated user
PlayerEndpoints.MapPlayerCard(api.MapGroup("/{sport}/players").RequireAuthorization());

// Insight endpoints — sport-scoped, any authenticated user
InsightEndpoints.Map(api.MapGroup("/{sport}/insights").RequireAuthorization());

// Bet tracking endpoints — sport-scoped, any authenticated user
BetEndpoints.Map(api.MapGroup("/{sport}/bets").RequireAuthorization());

// Hot bets endpoints — sport-scoped, any authenticated user
HotBetsEndpoints.Map(api.MapGroup("/{sport}/hot-bets").RequireAuthorization());

// Parlay suggestion endpoints — sport-scoped, any authenticated user
ParlayEndpoints.Map(api.MapGroup("/{sport}/parlays").RequireAuthorization());

// Custom line confidence checker — sport-scoped, any authenticated user
CustomLineEndpoints.Map(api.MapGroup("/{sport}/custom-line").RequireAuthorization());

// Accuracy tracker — sport-scoped, any authenticated user
AccuracyEndpoints.Map(api.MapGroup("/{sport}/accuracy").RequireAuthorization());

app.Run();
