using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using Serilog.Events;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using TimeManagementBackend.Config;
using TimeManagementBackend.Data;
using TimeManagementBackend.Middleware;
using TimeManagementBackend.Models;
using TimeManagementBackend.Models.DTOs;
using TimeManagementBackend.Services;

// Bootstrap logger for startup (before host is built)
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    // Load environment variables
    LoadEnvironmentVariables();

    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog((ctx, lc) => lc
        // No line per request: some links carry a token in their address (calendar feed, invites).
        .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
        .ReadFrom.Configuration(ctx.Configuration)
        .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}"));

    // Add services to the container
    builder.Services.AddControllers()
        .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen();

    // Register AutoMapper
    builder.Services.AddAutoMapper(cfg => cfg.AddProfile<AutoMapperProfile>());

    // Configure DbContext
    ConfigureDatabaseContext(builder);

    // Configure Identity
    ConfigureIdentity(builder);

    // Configure JWT Authentication
    ConfigureAuthentication(builder);

    // Configure CORS
    builder.Services.AddCors(options =>
    {
        var allowedOrigins = (Environment.GetEnvironmentVariable("CORS_ORIGINS")
            ?? (builder.Environment.IsDevelopment() ? "http://localhost:5173" : null))
            ?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            ?? throw new InvalidOperationException("CORS_ORIGINS environment variable must be set in production.");

        options.AddPolicy("AllowFrontend", policy =>
        {
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials(); // Required for HttpOnly cookie auth
        });
    });

    // Persist DataProtection keys in the database so they survive container recreation
    // and require no filesystem volume or ownership fixups (the app runs as non-root).
    builder.Services.AddDataProtection()
        .PersistKeysToDbContext<AppDbContext>()
        .SetApplicationName("Logr");

    // The visitor's address, for the rate limits. Read from right to left and only through private
    // networks (nginx, the server's own proxy), so the first public address counts. Whatever a visitor
    // puts in the header themselves is further to the left and never reached.
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
        options.ForwardLimit = null;
        foreach (var network in new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7" })
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    });

    // Configure Rate Limiting
    ConfigureRateLimiting(builder);

    // Register application services
    builder.Services.AddMemoryCache();
    builder.Services.AddSingleton<ITokenBlacklistService, TokenBlacklistService>();
    builder.Services.AddScoped<IWorkSessionService, WorkSessionService>();
    builder.Services.AddScoped<IOvertimeCalculationService, OvertimeCalculationService>();
    builder.Services.AddScoped<ISettlementService, SettlementService>();
    builder.Services.AddScoped<ITimeAdjustmentRequestService, TimeAdjustmentRequestService>();
    builder.Services.AddScoped<IAdminService, AdminService>();
    builder.Services.AddScoped<IVacationService, VacationService>();
    builder.Services.AddScoped<IVacationRequestService, VacationRequestService>();
    builder.Services.AddScoped<ICalendarService, CalendarService>();
    builder.Services.AddScoped<INotificationService, NotificationService>();
    builder.Services.AddHttpClient<IPublicHolidayService, PublicHolidayService>();
    builder.Services.AddHostedService<MissedClockInReminderService>();

    // Register email service (MailKit)
    var smtpConfig = new SmtpConfig
    {
        Host     = Environment.GetEnvironmentVariable("SMTP_HOST")     ?? string.Empty,
        Port     = int.TryParse(Environment.GetEnvironmentVariable("SMTP_PORT"), out var p) ? p : 587,
        User     = Environment.GetEnvironmentVariable("SMTP_USER")     ?? string.Empty,
        Password = Environment.GetEnvironmentVariable("SMTP_PASS")     ?? string.Empty,
        From     = Environment.GetEnvironmentVariable("SMTP_FROM")     ?? string.Empty,
    };
    builder.Services.AddSingleton(smtpConfig);
    builder.Services.AddScoped<IEmailService, EmailService>();

    var missingSmtp = new[] {
        (smtpConfig.Host,     "SMTP_HOST"),
        (smtpConfig.User,     "SMTP_USER"),
        (smtpConfig.Password, "SMTP_PASS"),
        (smtpConfig.From,     "SMTP_FROM"),
    }.Where(x => string.IsNullOrEmpty(x.Item1)).Select(x => x.Item2).ToList();
    if (missingSmtp.Count > 0)
        Log.Warning("SMTP misconfigured — email sending will fail. Missing or empty: {Vars}", string.Join(", ", missingSmtp));

    // Expose APP_URL / BACKEND_URL to configuration
    builder.Configuration["AppUrl"] = Environment.GetEnvironmentVariable("APP_URL") ?? "http://localhost:5173";
    builder.Configuration["BackendUrl"] = Environment.GetEnvironmentVariable("BACKEND_URL") ?? string.Empty;

    var app = builder.Build();

    // Auto-migrate on startup
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.Migrate();
    }

    // First, so everything after it sees the visitor's address instead of the proxy's.
    app.UseForwardedHeaders();

    // Use global exception handling middleware
    app.UseMiddleware<ExceptionHandlingMiddleware>();

    // Security headers
    app.Use(async (context, next) =>
    {
        context.Response.Headers.Append("X-Content-Type-Options", "nosniff");
        context.Response.Headers.Append("X-Frame-Options", "DENY");
        context.Response.Headers.Append("X-XSS-Protection", "1; mode=block");
        if (!app.Environment.IsDevelopment())
            context.Response.Headers.Append("Strict-Transport-Security", "max-age=31536000; includeSubDomains");
        await next();
    });

    // Configure the HTTP request pipeline
    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    // The session cookie also travels with requests from other sites under the same domain. A form or
    // script there can't set this header, the app's own client always does.
    app.Use(async (context, next) =>
    {
        var changesSomething = !HttpMethods.IsGet(context.Request.Method)
            && !HttpMethods.IsHead(context.Request.Method) && !HttpMethods.IsOptions(context.Request.Method);
        if (changesSomething && context.Request.Cookies.ContainsKey("access_token")
            && !context.Request.Headers.ContainsKey("X-Requested-With"))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new ErrorResponseDto { Message = "The X-Requested-With header is missing." });
            return;
        }
        await next();
    });

    app.UseHttpsRedirection();
    app.UseCors("AllowFrontend");
    app.UseRateLimiter();

    // Add authentication and authorization middleware
    app.UseAuthentication();
    app.UseAuthorization();

    app.MapControllers();

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}

// Configure Database Context
void ConfigureDatabaseContext(WebApplicationBuilder builder)
{
    var connectionString = Environment.GetEnvironmentVariable("CONNECTION_STRING")
        ?? builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("CONNECTION_STRING environment variable must be set. Please set it in your .env file.");

    builder.Services.AddDbContext<AppDbContext>(options =>
        options.UseNpgsql(connectionString));
}


// Configure Identity Services
void ConfigureIdentity(WebApplicationBuilder builder)
{
    builder.Services.AddIdentityCore<User>(options =>
    {
        // Password settings
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequiredLength = 8;

        // User settings
        options.User.RequireUniqueEmail = true;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

    // Register JwtService
    builder.Services.AddScoped<JwtService>();
}

// Configure JWT Authentication
void ConfigureAuthentication(WebApplicationBuilder builder)
{
    // Get JWT settings from environment variables
    var jwtConfig = new JwtConfig
    {
        Issuer = Environment.GetEnvironmentVariable("JWT_ISSUER") ??
                 builder.Configuration["JWT:Issuer"] ??
                 "TimeManagementAPI",

        Audience = Environment.GetEnvironmentVariable("JWT_AUDIENCE") ??
                   builder.Configuration["JWT:Audience"] ??
                   "TimeManagementAPI",

        Secret = Environment.GetEnvironmentVariable("JWT_SECRET") ?? string.Empty,

        ExpiryInMinutes = int.TryParse(
            Environment.GetEnvironmentVariable("JWT_EXPIRY_MINUTES") ??
            builder.Configuration["JWT:ExpiryInMinutes"] ??
            "60", out var minutes) ? minutes : 60
    };

    // Refuse to start instead of failing at the first login.
    if (jwtConfig.Secret.Length < 32)
        throw new InvalidOperationException("JWT_SECRET environment variable must be set to at least 32 characters.");

    // Register the JWT config for dependency injection
    builder.Services.AddSingleton(jwtConfig);

    builder.Services.AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
    })
    .AddJwtBearer(options =>
    {
        options.SaveToken = true;
        options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtConfig.Issuer,
            ValidAudience = jwtConfig.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtConfig.Secret)),
            ClockSkew = TimeSpan.Zero
        };
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                // Read JWT from HttpOnly cookie; fall back to Authorization header
                if (context.Request.Cookies.TryGetValue("access_token", out var cookieToken))
                    context.Token = cookieToken;
                return Task.CompletedTask;
            },
            OnTokenValidated = async context =>
            {
                var blacklist = context.HttpContext.RequestServices
                    .GetRequiredService<ITokenBlacklistService>();
                var jti = context.Principal?.FindFirst(
                    System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti)?.Value;
                if (jti != null && blacklist.IsRevoked(jti))
                {
                    context.Fail("Token has been revoked.");
                    return;
                }

                // Re-check IsDisabled on every request rather than only revoking the token that
                // was active at disable-time: a disabled employee may hold several valid tokens
                // (multiple devices, "remember me" sessions up to 90 days) that a single-jti
                // revoke wouldn't reach. The stamp does the same after a new password or email.
                var userManager = context.HttpContext.RequestServices
                    .GetRequiredService<UserManager<User>>();
                var user = context.Principal == null
                    ? null
                    : await userManager.GetUserAsync(context.Principal);
                if (user == null || user.IsDisabled)
                    context.Fail("Account has been disabled.");
                else if (!JwtService.IsCurrent(context.Principal!, user))
                    context.Fail("The account's password or email changed since this session started.");
            }
        };
    });
}

// Configure Rate Limiting
void ConfigureRateLimiting(WebApplicationBuilder builder)
{
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        options.OnRejected = async (context, token) =>
        {
            context.HttpContext.Response.ContentType = "application/json";
            var payload = JsonSerializer.Serialize(
                new ErrorResponseDto { Message = "Too many requests. Please try again later.", Code = "RATE_LIMIT_EXCEEDED" },
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            await context.HttpContext.Response.WriteAsync(payload, token);
        };

        // Changing the password or profile: both check the current password. Apart from login, so
        // guessing here doesn't stop anybody from logging in.
        options.AddPolicy<string>("password-check-limit", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(5),
                    QueueLimit = 0
                }));

        // Login: 10 attempts per 5 minutes per IP
        options.AddPolicy<string>("login-limit", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(5),
                    QueueLimit = 0
                }));

        // Invite accept: 5 attempts per hour per IP
        options.AddPolicy<string>("invite-accept-limit", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 5,
                    Window = TimeSpan.FromHours(1),
                    QueueLimit = 0
                }));

        // Calendar feed: 60 fetches per hour per IP (calendar apps sync every few hours)
        options.AddPolicy<string>("calendar-feed-limit", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 60,
                    Window = TimeSpan.FromHours(1),
                    QueueLimit = 0
                }));
    });
}

// Helper method to load .env file if present
void LoadEnvironmentVariables()
{
    var envFile = Path.Combine(Directory.GetCurrentDirectory(), ".env");
    if (!File.Exists(envFile))
    {
        Log.Information("No .env file found. Using configuration values or defaults.");
        return;
    }

    try
    {
        foreach (var line in File.ReadAllLines(envFile))
        {
            // Skip empty lines and comments
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
                continue;

            var parts = line.Split('=', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
            {
                // Not the line itself: it can be part of a secret.
                Log.Warning("Skipped a line without a value in the .env file.");
                continue;
            }

            var key = parts[0].Trim();
            var value = parts[1].Trim();

            // Remove quotes if they exist
            if ((value.StartsWith("\"") && value.EndsWith("\"")) ||
                (value.StartsWith("'") && value.EndsWith("'")))
            {
                value = value.Substring(1, value.Length - 2);
            }

            // Don't override existing environment variables
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
            {
                Environment.SetEnvironmentVariable(key, value);
            }
        }
        Log.Information(".env file loaded successfully.");
    }
    catch (Exception ex)
    {
        Log.Error(ex, "Error loading .env file");
    }
}
