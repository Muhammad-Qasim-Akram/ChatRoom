using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ChatRoom.Api.BackgroundServices;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Health;
using ChatRoom.Api.Middleware;
using ChatRoom.Api.Realtime;
using ChatRoom.Api.Security;
using ChatRoom.Api.Services;
using ChatRoom.Api.Storage;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Threading.RateLimiting;

var seedSystemOnly = args.Any(argument =>
    string.Equals(argument, "--seed-system", StringComparison.OrdinalIgnoreCase));
var builderArgs = seedSystemOnly
    ? args.Where(argument => !string.Equals(argument, "--seed-system", StringComparison.OrdinalIgnoreCase)).ToArray()
    : args;
var builder = WebApplication.CreateBuilder(builderArgs);

// Load user secrets in every environment (CreateBuilder only adds them in
// Development). On a deployed server no secrets file exists, so this is a
// no-op there; locally it lets a Production run use the same secrets
// (Jwt:SigningKey, ConnectionStrings:Default, Email:*, ...) without env vars.
builder.Configuration.AddUserSecrets<Program>();

// A seed-only operation uses only database configuration and never starts
// hosted services or the HTTP listener.
if (seedSystemOnly)
{
    var seedConnectionString = builder.Configuration.GetConnectionString("Default");
    if (string.IsNullOrWhiteSpace(seedConnectionString))
        throw new InvalidOperationException("ConnectionStrings:Default is not configured for system seeding.");

    var seedOptions = new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(seedConnectionString)
        .Options;
    await using var seedDb = new AppDbContext(seedOptions);
    await DatabaseStartupInitializer.InitializeAsync(seedDb);
    return;
}

// ---------------------------------------------------------------------------
// SERVICES (dependency injection container).
// In Django you "import" things and they are globally available; in ASP.NET you
// register services here and they are injected via constructor parameters.
// ---------------------------------------------------------------------------

// snake_case JSON so the API matches what Django/DRF returned (e.g. date_joined).
// This single policy replaces the need for per-field naming in every DTO.
builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        // All DateTime values serialize as UTC ISO-8601 with trailing 'Z'.
        o.JsonSerializerOptions.Converters.Add(new UtcDateTimeJsonConverter());
    });

// Model-binding validation uses the same DRF-style shape as service validation:
// 400 { "snake_case_field": ["message"] } instead of ASP.NET ProblemDetails.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(o =>
{
    o.InvalidModelStateResponseFactory = context =>
    {
        var errors = context.ModelState
            .Where(e => e.Value?.Errors.Count > 0)
            .ToDictionary(
                e => ToSnakeCaseField(e.Key),
                e => e.Value!.Errors.Select(x => x.ErrorMessage).ToArray());
        return new Microsoft.AspNetCore.Mvc.BadRequestObjectResult(errors);
    };
});

static string ToSnakeCaseField(string key)
{
    var name = key.StartsWith("$.") ? key[2..] : key;
    var sb = new System.Text.StringBuilder();
    foreach (var c in name)
    {
        if (char.IsUpper(c) && sb.Length > 0) sb.Append('_');
        sb.Append(char.ToLowerInvariant(c));
    }
    return sb.ToString();
}

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Register the DbContext. The connection string comes from configuration
// (appsettings / user-secrets / environment) — never hardcoded here.
var connectionString = builder.Configuration.GetConnectionString("Default");
builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));

// JWT settings (Jwt section). SigningKey is a secret -> user-secrets / env.
var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
ProductionConfigValidator.ValidateJwtSigningKey(jwt.SigningKey);
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));

// Health checks
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseReadinessHealthCheck>("database", tags: new[] { "ready" });

// Auth options
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection("Auth"));
builder.Services.Configure<SignupOptions>(builder.Configuration.GetSection("Signup"));
builder.Services.Configure<PasswordResetOptions>(builder.Configuration.GetSection("PasswordReset"));
builder.Services.Configure<RoomsOptions>(builder.Configuration.GetSection("Rooms"));
builder.Services.Configure<MessagesOptions>(builder.Configuration.GetSection("Messages"));
builder.Services.Configure<ReactionsOptions>(builder.Configuration.GetSection("Reactions"));
builder.Services.Configure<WebSocketsOptions>(builder.Configuration.GetSection("WebSockets"));
builder.Services.Configure<RequestsOptions>(builder.Configuration.GetSection("Requests"));
builder.Services.Configure<ReportsOptions>(builder.Configuration.GetSection("Reports"));
builder.Services.AddSingleton<IWsTicketService>(sp =>
    new InMemoryWsTicketService(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<WebSocketsOptions>>().Value));

// Email options
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection("Email"));

// Rate limiting
builder.Services.AddRateLimiter(options =>
{
    var authOptions = builder.Configuration.GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions();

    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        RateLimitPartition.GetFixedWindowLimiter("global", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authOptions.GlobalEmergencyPermitLimit,
            Window = TimeSpan.FromSeconds(authOptions.GlobalEmergencyWindowSeconds),
        }));

    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        var window = 60;
        if (context.Lease.TryGetMetadata("RetryAfter", out object? metadata) && metadata is TimeSpan ts)
        {
            window = (int)ts.TotalSeconds;
        }
        context.HttpContext.Response.Headers["Retry-After"] = window.ToString();
        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(new { error = "rate_limited", retry_after_seconds = window }, token);
    };

    // Auth rate limiting with per-IP and per-account partitions.
    // Partition keys are resolved from HttpContext.Items["RateLimit:Ip"] and
    // HttpContext.Items["RateLimit:Account"], populated by AuthRateLimitContextMiddleware
    // (registered in the pipeline before UseRateLimiter).

    string IpPartitionKey(HttpContext ctx) => NormalizeClientIp(ctx.Connection.RemoteIpAddress);

    static string NormalizeClientIp(IPAddress? ip)
    {
        if (ip is null)
            return "unknown";

        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        return ip.ToString().ToLowerInvariant();
    }

    string AccountPartitionKey(HttpContext ctx) =>
        ctx.Items.TryGetValue("RateLimit:Account", out var account) && account is string acct && !string.IsNullOrWhiteSpace(acct)
            ? $"acct:{acct}"
            : "anon";

    int PerAccountPermitLimit(int perIpLimit) => Math.Max(perIpLimit * 3, 30);

    // Login: per-IP + per-account + global emergency.
    options.AddPolicy("auth_login_per_ip", ctx => RateLimitPartition.GetFixedWindowLimiter(
        IpPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authOptions.Login.PermitLimit,
            Window = TimeSpan.FromSeconds(authOptions.Login.WindowSeconds),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    options.AddPolicy("auth_login_per_account", ctx => RateLimitPartition.GetFixedWindowLimiter(
        AccountPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = PerAccountPermitLimit(authOptions.Login.PermitLimit),
            Window = TimeSpan.FromSeconds(authOptions.Login.WindowSeconds),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    // Register: per-IP only (no account exists yet).
    options.AddPolicy("auth_register_per_ip", ctx => RateLimitPartition.GetFixedWindowLimiter(
        IpPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authOptions.Register.PermitLimit,
            Window = TimeSpan.FromSeconds(authOptions.Register.WindowSeconds),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    // Verify email: per-IP only.
    options.AddPolicy("auth_verify_email_per_ip", ctx => RateLimitPartition.GetFixedWindowLimiter(
        IpPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authOptions.VerifyEmail.PermitLimit,
            Window = TimeSpan.FromSeconds(authOptions.VerifyEmail.WindowSeconds),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    // Resend verification: per-IP only.
    options.AddPolicy("auth_resend_verification_per_ip", ctx => RateLimitPartition.GetFixedWindowLimiter(
        IpPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authOptions.ResendVerification.PermitLimit,
            Window = TimeSpan.FromSeconds(authOptions.ResendVerification.WindowSeconds),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    // Forgot password: per-IP only.
    options.AddPolicy("auth_forgot_password_per_ip", ctx => RateLimitPartition.GetFixedWindowLimiter(
        IpPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authOptions.ForgotPassword.PermitLimit,
            Window = TimeSpan.FromSeconds(authOptions.ForgotPassword.WindowSeconds),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    // Reset password: per-IP only.
    options.AddPolicy("auth_reset_password_per_ip", ctx => RateLimitPartition.GetFixedWindowLimiter(
        IpPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authOptions.ResetPassword.PermitLimit,
            Window = TimeSpan.FromSeconds(authOptions.ResetPassword.WindowSeconds),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    // Change password: per-IP only (authenticated endpoint).
    options.AddPolicy("auth_change_password_per_ip", ctx => RateLimitPartition.GetFixedWindowLimiter(
        IpPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authOptions.ChangePassword.PermitLimit,
            Window = TimeSpan.FromSeconds(authOptions.ChangePassword.WindowSeconds),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    // Username availability: per-IP only.
    options.AddPolicy("auth_username_available_per_ip", ctx => RateLimitPartition.GetFixedWindowLimiter(
        IpPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authOptions.UsernameAvailable.PermitLimit,
            Window = TimeSpan.FromSeconds(authOptions.UsernameAvailable.WindowSeconds),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    // Refresh: per-IP only.
    options.AddPolicy("auth_refresh_per_ip", ctx => RateLimitPartition.GetFixedWindowLimiter(
        IpPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 50,
            Window = TimeSpan.FromMinutes(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    // Signup policies (configured via SignupOptions)
    var signupOptions = builder.Configuration.GetSection("Signup").Get<SignupOptions>() ?? new SignupOptions();
    options.AddPolicy("signup_start", ctx => RateLimitPartition.GetFixedWindowLimiter(
        IpPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = signupOptions.MaxRequestsPerIpPerDay,
            Window = TimeSpan.FromHours(24),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));
    options.AddPolicy("signup_validate", ctx => RateLimitPartition.GetFixedWindowLimiter(
        IpPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));
    options.AddPolicy("signup_complete", ctx => RateLimitPartition.GetFixedWindowLimiter(
        IpPartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    // Room endpoints (per-user partitions, configured via RoomsOptions).
    var roomsOptions = builder.Configuration.GetSection("Rooms").Get<RoomsOptions>() ?? new RoomsOptions();

    string PartitionKey(HttpContext ctx) =>
        ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? ctx.Connection.RemoteIpAddress?.ToString()
        ?? "anonymous";

    options.AddPolicy("rooms_join", ctx => RateLimitPartition.GetFixedWindowLimiter(PartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = roomsOptions.Join.PermitLimit,
        Window = TimeSpan.FromSeconds(roomsOptions.Join.WindowSeconds),
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        QueueLimit = 0,
    }));
    options.AddPolicy("rooms_discover", ctx => RateLimitPartition.GetFixedWindowLimiter(PartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = roomsOptions.Discover.PermitLimit,
        Window = TimeSpan.FromSeconds(roomsOptions.Discover.WindowSeconds),
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        QueueLimit = 0,
    }));
    options.AddPolicy("rooms_mark_read", ctx => RateLimitPartition.GetFixedWindowLimiter(PartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = roomsOptions.MarkRead.PermitLimit,
        Window = TimeSpan.FromSeconds(roomsOptions.MarkRead.WindowSeconds),
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        QueueLimit = 0,
    }));
    // Phase 1 hardening item 3: user search / room member search / profile lookup.
    options.AddPolicy("chat_search", ctx => RateLimitPartition.GetFixedWindowLimiter(PartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = roomsOptions.Search.PermitLimit,
        Window = TimeSpan.FromSeconds(roomsOptions.Search.WindowSeconds),
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        QueueLimit = 0,
    }));
    options.AddPolicy("chat_profile", ctx => RateLimitPartition.GetFixedWindowLimiter(PartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = roomsOptions.Profile.PermitLimit,
        Window = TimeSpan.FromSeconds(roomsOptions.Profile.WindowSeconds),
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        QueueLimit = 0,
    }));
    // Phase 2: ticket issuance (per user) and presence lookups (per user).
    options.AddPolicy("ws_ticket", ctx => RateLimitPartition.GetFixedWindowLimiter(PartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = 30,
        Window = TimeSpan.FromSeconds(60),
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        QueueLimit = 0,
    }));
    options.AddPolicy("chat_presence", ctx => RateLimitPartition.GetFixedWindowLimiter(PartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = roomsOptions.Profile.PermitLimit,
        Window = TimeSpan.FromSeconds(roomsOptions.Profile.WindowSeconds),
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        QueueLimit = 0,
    }));
    // Phase 3: requests/blocks/reports per-user limits.
    options.AddPolicy("chat_requests", ctx => RateLimitPartition.GetFixedWindowLimiter(PartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = 30,
        Window = TimeSpan.FromSeconds(60),
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        QueueLimit = 0,
    }));
    options.AddPolicy("chat_blocks", ctx => RateLimitPartition.GetFixedWindowLimiter(PartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = 30,
        Window = TimeSpan.FromSeconds(60),
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        QueueLimit = 0,
    }));
    // Phase 4: session list/revoke.
    options.AddPolicy("auth_sessions", ctx => RateLimitPartition.GetFixedWindowLimiter(PartitionKey(ctx), _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = 60,
        Window = TimeSpan.FromSeconds(60),
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        QueueLimit = 0,
    }));
});

// Forwarded headers for correct client IP behind reverse proxy
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    ForwardedHeadersConfiguration.Configure(options, builder.Configuration);
});

// Authentication: JWT bearer (replaces SimpleJWT). [Authorize] then protects endpoints.
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    });
builder.Services.AddAuthorization();

// App services.
builder.Services.AddSingleton<IPasswordHasher<User>, DjangoPasswordHasher>(); // Django-compatible hashing
builder.Services.AddScoped<ITokenService, TokenService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddSingleton<LoginFailureTracker>();

// Token version cache for access token revocation (Fix 4)
builder.Services.AddMemoryCache();
builder.Services.AddScoped<ITokenVersionCache, TokenVersionCache>();

// Email services
builder.Services.AddSingleton<IEmailQueue, ChannelEmailQueue>();
builder.Services.AddHostedService<EmailBackgroundService>();
var emailOptions = builder.Configuration.GetSection("Email").Get<EmailOptions>() ?? new EmailOptions();
var smtpValues = new Dictionary<string, string?>
{
    ["Email:Host"] = emailOptions.Host,
    ["Email:User"] = emailOptions.User,
    ["Email:Password"] = emailOptions.Password,
    ["Email:From"] = emailOptions.From,
};
var missingSmtpValues = smtpValues
    .Where(kv => string.IsNullOrWhiteSpace(kv.Value))
    .Select(kv => kv.Key)
    .ToArray();
if (missingSmtpValues.Length == 0)
{
    builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
}
else if (missingSmtpValues.Length < smtpValues.Count)
{
    throw new InvalidOperationException(
        $"Incomplete SMTP configuration. Missing: {string.Join(", ", missingSmtpValues)}. " +
        "Set Email:Host, Email:User, Email:Password, and Email:From together via user-secrets or environment variables.");
}
else
{
    builder.Services.AddSingleton<IEmailSender, ConsoleEmailSender>();
}

// Chat services (rooms, messages, reactions, notifications, profile).
builder.Services.AddScoped<IRoomAccessService, RoomAccessService>(); // single visibility check
builder.Services.AddScoped<IRoomsService, RoomsService>();
builder.Services.AddScoped<IMessagesService, MessagesService>();
builder.Services.AddScoped<IReactionsService, ReactionsService>();
builder.Services.AddScoped<IMessageRequestsService, MessageRequestsService>();
builder.Services.AddScoped<IBlocksService, BlocksService>();
builder.Services.AddScoped<INotificationsService, NotificationsService>();
builder.Services.AddScoped<IProfileService, ProfileService>();
builder.Services.AddScoped<ISettingsService, SettingsService>();
builder.Services.AddScoped<IPrivacyPolicy, PrivacyPolicy>();
builder.Services.Configure<CallsOptions>(builder.Configuration.GetSection("Calls"));
builder.Services.Configure<LiveKitOptions>(builder.Configuration.GetSection("LiveKit"));
builder.Services.Configure<GroqOptions>(builder.Configuration.GetSection("Groq"));
builder.Services.AddScoped<IRobotService, RobotService>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<ICallProvider, LiveKitCallProvider>();
builder.Services.AddSingleton<ICallInviteRateLimiter, InMemoryCallInviteRateLimiter>();
builder.Services.AddSingleton<MessageSendRateLimiter>(sp =>
    new MessageSendRateLimiter(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<MessagesOptions>>().Value));
builder.Services.AddScoped<ICallsService, CallsService>();

// Realtime: swappable connection manager (raw WebSocket now, SignalR later) + per-request service.
builder.Services.AddSingleton<IRoomConnectionManager, WebSocketRoomConnectionManager>();
builder.Services.AddSingleton<IUserConnectionManager, WebSocketUserConnectionManager>();
builder.Services.AddScoped<IRealtimeService, RealtimeService>();

// File storage (S3-compatible: R2 / S3 / MinIO). Secrets come from user-secrets / env.
// In Testing we swap IFileStorage for a fake (see CustomWebApplicationFactory), so we do
// not require real storage config there.
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection("Storage"));
if (!builder.Environment.IsEnvironment("Testing"))
{
    var storage = builder.Configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions();
    var endpoint = string.IsNullOrWhiteSpace(storage.ServiceUrl) ? storage.Endpoint : storage.ServiceUrl;
    if (string.IsNullOrWhiteSpace(endpoint) ||
        string.IsNullOrWhiteSpace(storage.AccessKey) ||
        string.IsNullOrWhiteSpace(storage.SecretKey))
    {
        throw new InvalidOperationException(
            "Storage is not configured. Set Storage:ServiceUrl (or Storage:Endpoint), Storage:AccessKey, " +
            "Storage:SecretKey (user-secrets or env Storage__ServiceUrl etc.). See docker-compose.yml for local MinIO.");
    }
}
builder.Services.AddSingleton<IFileStorage, S3FileStorage>();
builder.Services.AddScoped<IFileService, FilesService>();
builder.Services.AddScoped<ChatRoom.Api.Files.IThumbnailService, ChatRoom.Api.Files.ThumbnailService>();

// Background: remove abandoned uploads / never-sent files after 24h.
builder.Services.AddHostedService<ChatRoom.Api.BackgroundServices.UploadCleanupService>();
// Background: verify claimed hashes after upload (dedup integrity).
builder.Services.AddHostedService<ChatRoom.Api.BackgroundServices.FileVerificationService>();
builder.Services.AddHostedService<ChatRoom.Api.BackgroundServices.CallReconcilerService>();
// Background: clean up expired email tokens and refresh tokens.
builder.Services.AddHostedService<ChatRoom.Api.BackgroundServices.AuthCleanupService>();

// The API origin is separate from the object-store CORS policy used by presigned URLs.
var corsOrigins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? Array.Empty<string>();
if (builder.Environment.IsDevelopment() && corsOrigins.Length == 0)
    corsOrigins = new[] { "http://localhost:3000" };
if (!builder.Environment.IsDevelopment() &&
    !builder.Environment.IsEnvironment("Testing") &&
    corsOrigins.Length == 0)
{
    throw new InvalidOperationException("Configure Cors:Origins with the frontend origin(s).");
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
        policy.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod());
});

var app = builder.Build();

// Production host filtering: fail fast when the wildcard or an empty AllowedHosts
// is used, so operators must explicitly configure the API hostname(s). The Host
// Filtering middleware consumes the same AllowedHosts configuration.
if (app.Environment.IsProduction())
{
    var allowedHosts = app.Configuration.GetSection("AllowedHosts").Get<string[]>() ?? Array.Empty<string>();
    ProductionConfigValidator.ValidateProductionAllowedHosts(allowedHosts);
}

// Keep application record seeding separate from schema migration. Apply EF
// migrations deliberately with `dotnet ef database update` before starting the API.
if (!app.Environment.IsEnvironment("Testing"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await DatabaseStartupInitializer.InitializeAsync(db);
}

// ---------------------------------------------------------------------------
// HTTP PIPELINE (middleware order matters — the ASP.NET equivalent of Django's
// MIDDLEWARE list; order here is the order requests flow through).
// ---------------------------------------------------------------------------

// Forwarded headers (must be before authentication/rate limiting).
// Only process X-Forwarded-For/X-Forwarded-Proto when trusted proxies or
// networks are explicitly configured. With no trusted proxies, client-supplied
// forwarded headers are ignored (fail-closed) to prevent IP spoofing.
var forwardedSection = app.Configuration.GetSection("ForwardedHeaders");
var hasTrustedProxies = forwardedSection.GetSection("KnownProxies").GetChildren().Any()
    || !string.IsNullOrWhiteSpace(forwardedSection["KnownProxies"]);
var hasTrustedNetworks = forwardedSection.GetSection("KnownNetworks").GetChildren().Any()
    || !string.IsNullOrWhiteSpace(forwardedSection["KnownNetworks"]);

if (hasTrustedProxies || hasTrustedNetworks)
{
    app.UseForwardedHeaders();
}
else if (app.Environment.IsProduction())
{
    app.Logger.LogWarning(
        "No trusted proxies or networks configured (ForwardedHeaders:KnownProxies / " +
        "ForwardedHeaders:KnownNetworks). Forwarded headers (X-Forwarded-For, " +
        "X-Forwarded-Proto) will not be processed. Client IP and scheme come from " +
        "the direct connection only. Configure trusted proxies when behind a " +
        "reverse proxy.");
}

// 500 handler (innermost safety net). Writes DRF-style { detail } JSON.
app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new { detail = "Internal server error" });
    });
});

// Maps our ValidationException -> 400 {field:[msg]} and UnauthorizedException -> 401 {detail}.
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("AllowFrontend");

app.UseMiddleware<AuthRateLimitContextMiddleware>(); // extract IP/account for rate-limit partitioning
app.UseRateLimiter();
app.UseWebSockets();                       // enable raw WebSocket support (Django Channels equivalent)
app.UseMiddleware<ChatWebSocketMiddleware>(); // handles ws/chat/{slug}/?token=...

app.UseAuthentication(); // must come before UseAuthorization
app.UseMiddleware<TokenVersionValidationMiddleware>(); // validate token version (Fix 4)
app.UseAuthorization();

app.MapControllers();

app.Run();

// Exposed so integration tests (WebApplicationFactory<Program>) can boot the app.
public partial class Program { }



