using System.Data.Common;
using ChatRoom.Api.BackgroundServices;
using ChatRoom.Api.Data;
using ChatRoom.Api.Services;
using ChatRoom.Api.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using System.Threading.Channels;

namespace ChatRoom.Tests;

// Boots the real API with a throwaway SQLite in-memory database and test JWT config,
// so integration tests exercise the actual controllers/middleware/JSON pipeline.
//
// Config is supplied via environment variables (read by WebApplication.CreateBuilder
// at startup) because the factory's ConfigureAppConfiguration runs too late for the
// app's own configuration reads. Test parallelization is disabled (see AssemblyInfo)
// so these process-wide env vars don't race between classes.
public class CustomWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly DbConnection _connection;
    private readonly FakeFileStorage _storage = new();
    private readonly FakeCallProvider _callProvider = new();
    private readonly FakeEmailSender _emailSender = new();
    private readonly FakeEmailQueue _emailQueue;

    // Test access to the fake storage (e.g. to push uploaded part bytes).
    public FakeFileStorage Storage => _storage;
    public FakeCallProvider CallProvider => _callProvider;
    public FakeEmailSender EmailSender => _emailSender;

    public CustomWebApplicationFactory()
    {
        _emailQueue = new FakeEmailQueue(_emailSender);
        
        Environment.SetEnvironmentVariable("Jwt__Issuer", "TestIssuer");
        Environment.SetEnvironmentVariable("Jwt__Audience", "TestAudience");
        Environment.SetEnvironmentVariable("Jwt__SigningKey", "test_signing_key_1234567890_abcdefghijklmnop");
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", "Host=localhost;Database=test;Username=test;Password=test");
        Environment.SetEnvironmentVariable("Auth__RequireVerifiedEmail", "false");
        if (Environment.GetEnvironmentVariable("Auth__LegacyRegistrationEnabled") is null)
            Environment.SetEnvironmentVariable("Auth__LegacyRegistrationEnabled", "true");
        // Older protocol tests intentionally exercise query-token compatibility.
        // A test can explicitly set false before constructing this factory.
        if (Environment.GetEnvironmentVariable("WebSockets__AllowQueryToken") is null)
            Environment.SetEnvironmentVariable("WebSockets__AllowQueryToken", "true");
        // Disable rate limiting for tests - high limits + 1 second windows
        // Only set if not already configured by the test (allows rate-limit tests to use low limits).
        if (Environment.GetEnvironmentVariable("Auth__Login__PermitLimit") is null)
            Environment.SetEnvironmentVariable("Auth__Login__PermitLimit", "1000");
        if (Environment.GetEnvironmentVariable("Auth__Login__WindowSeconds") is null)
            Environment.SetEnvironmentVariable("Auth__Login__WindowSeconds", "1");
        if (Environment.GetEnvironmentVariable("Auth__Register__PermitLimit") is null)
            Environment.SetEnvironmentVariable("Auth__Register__PermitLimit", "1000");
        if (Environment.GetEnvironmentVariable("Auth__Register__WindowSeconds") is null)
            Environment.SetEnvironmentVariable("Auth__Register__WindowSeconds", "1");
        if (Environment.GetEnvironmentVariable("Auth__VerifyEmail__PermitLimit") is null)
            Environment.SetEnvironmentVariable("Auth__VerifyEmail__PermitLimit", "1000");
        if (Environment.GetEnvironmentVariable("Auth__VerifyEmail__WindowSeconds") is null)
            Environment.SetEnvironmentVariable("Auth__VerifyEmail__WindowSeconds", "1");
        if (Environment.GetEnvironmentVariable("Auth__ResendVerification__PermitLimit") is null)
            Environment.SetEnvironmentVariable("Auth__ResendVerification__PermitLimit", "1000");
        if (Environment.GetEnvironmentVariable("Auth__ResendVerification__WindowSeconds") is null)
            Environment.SetEnvironmentVariable("Auth__ResendVerification__WindowSeconds", "1");
        if (Environment.GetEnvironmentVariable("Auth__ResendVerificationHourly__PermitLimit") is null)
            Environment.SetEnvironmentVariable("Auth__ResendVerificationHourly__PermitLimit", "1000");
        if (Environment.GetEnvironmentVariable("Auth__ResendVerificationHourly__WindowSeconds") is null)
            Environment.SetEnvironmentVariable("Auth__ResendVerificationHourly__WindowSeconds", "1");
        if (Environment.GetEnvironmentVariable("Auth__ForgotPassword__PermitLimit") is null)
            Environment.SetEnvironmentVariable("Auth__ForgotPassword__PermitLimit", "1000");
        if (Environment.GetEnvironmentVariable("Auth__ForgotPassword__WindowSeconds") is null)
            Environment.SetEnvironmentVariable("Auth__ForgotPassword__WindowSeconds", "1");
        if (Environment.GetEnvironmentVariable("Auth__ForgotPasswordHourly__PermitLimit") is null)
            Environment.SetEnvironmentVariable("Auth__ForgotPasswordHourly__PermitLimit", "1000");
        if (Environment.GetEnvironmentVariable("Auth__ForgotPasswordHourly__WindowSeconds") is null)
            Environment.SetEnvironmentVariable("Auth__ForgotPasswordHourly__WindowSeconds", "1");
        if (Environment.GetEnvironmentVariable("Auth__ResetPassword__PermitLimit") is null)
            Environment.SetEnvironmentVariable("Auth__ResetPassword__PermitLimit", "1000");
        if (Environment.GetEnvironmentVariable("Auth__ResetPassword__WindowSeconds") is null)
            Environment.SetEnvironmentVariable("Auth__ResetPassword__WindowSeconds", "1");
        if (Environment.GetEnvironmentVariable("Auth__UsernameAvailable__PermitLimit") is null)
            Environment.SetEnvironmentVariable("Auth__UsernameAvailable__PermitLimit", "1000");
        if (Environment.GetEnvironmentVariable("Auth__UsernameAvailable__WindowSeconds") is null)
            Environment.SetEnvironmentVariable("Auth__UsernameAvailable__WindowSeconds", "1");
        if (Environment.GetEnvironmentVariable("Auth__ChangePassword__PermitLimit") is null)
            Environment.SetEnvironmentVariable("Auth__ChangePassword__PermitLimit", "1000");
        if (Environment.GetEnvironmentVariable("Auth__ChangePassword__WindowSeconds") is null)
            Environment.SetEnvironmentVariable("Auth__ChangePassword__WindowSeconds", "1");
        if (Environment.GetEnvironmentVariable("Auth__GlobalEmergencyPermitLimit") is null)
            Environment.SetEnvironmentVariable("Auth__GlobalEmergencyPermitLimit", "1000");
        if (Environment.GetEnvironmentVariable("Auth__GlobalEmergencyWindowSeconds") is null)
            Environment.SetEnvironmentVariable("Auth__GlobalEmergencyWindowSeconds", "1");
        if (Environment.GetEnvironmentVariable("Auth__LoginAccountFailureThreshold") is null)
            Environment.SetEnvironmentVariable("Auth__LoginAccountFailureThreshold", "1000");
        // NOTE: Signup options are NOT set here - tests must set them before creating the factory
        // to avoid test pollution. Defaults from appsettings.json will be used if not set.

        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureServices(services =>
        {
            // Remove the app's Npgsql DbContext + options, swap in SQLite on a shared connection.
            var toRemove = services.Where(d =>
                d.ServiceType == typeof(AppDbContext) ||
                d.ServiceType.FullName?.Contains("DbContextOptions") == true ||
                d.ServiceType.FullName?.Contains("IDbContextOptionsConfiguration") == true).ToList();
            foreach (var d in toRemove) services.Remove(d);

            services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection));

            // Swap the real S3 storage for the in-memory fake.
            var storage = services.Where(d => d.ServiceType == typeof(IFileStorage)).ToList();
            foreach (var d in storage) services.Remove(d);
            services.AddSingleton<IFileStorage>(_storage);

            var callProvider = services.Where(d => d.ServiceType == typeof(ChatRoom.Api.Services.ICallProvider)).ToList();
            foreach (var descriptor in callProvider) services.Remove(descriptor);
            services.AddSingleton<ChatRoom.Api.Services.ICallProvider>(_callProvider);

            // Replace email sender with fake for testing
            var emailSender = services.Where(d => d.ServiceType == typeof(IEmailSender)).ToList();
            foreach (var d in emailSender) services.Remove(d);
            services.AddSingleton<IEmailSender>(_emailSender);

            // Replace email queue with synchronous fake for testing
            var emailQueue = services.Where(d => d.ServiceType == typeof(IEmailQueue)).ToList();
            foreach (var d in emailQueue) services.Remove(d);
            services.AddSingleton<IEmailQueue>(_emailQueue);

            // Remove the background email service since we use synchronous queue
            var emailBgService = services.Where(d => d.ServiceType == typeof(IHostedService) &&
                d.ImplementationType?.Name == "EmailBackgroundService").ToList();
            foreach (var d in emailBgService) services.Remove(d);

            // Ensure env-var-driven AuthOptions take effect (env vars are read by
            // WebApplication.CreateBuilder before ConfigureWebHost; PostConfigure
            // guarantees they are applied to the bound options instance).
            services.PostConfigure<AuthOptions>(options =>
            {
                var legacyReg = Environment.GetEnvironmentVariable("Auth__LegacyRegistrationEnabled");
                if (legacyReg is not null && bool.TryParse(legacyReg, out var result))
                    options.LegacyRegistrationEnabled = result;
                var requireVerified = Environment.GetEnvironmentVariable("Auth__RequireVerifiedEmail");
                if (requireVerified is not null && bool.TryParse(requireVerified, out var rvResult))
                    options.RequireVerifiedEmail = rvResult;
            });
        });
    }

    public AppDbContext CreateContext()
    {
        var scope = Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>();
    }

    public void EnsureDb()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();
    }

    /// <summary>
    /// Clears all data from every application table so tests start from a clean state.
    /// The shared in-memory SQLite connection persists across tests in the same class,
    /// so data must be explicitly removed between tests.
    /// </summary>
    public void CleanDatabase()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = OFF";
        cmd.ExecuteNonQuery();

        var tables = new List<string>();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name != '__EFMigrationsHistory'";
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                tables.Add(reader.GetString(0));
        }

        foreach (var table in tables)
        {
            cmd.CommandText = $"DELETE FROM \"{table}\"";
            cmd.ExecuteNonQuery();
        }

        cmd.CommandText = "DELETE FROM sqlite_sequence";
        cmd.ExecuteNonQuery();

        cmd.CommandText = "PRAGMA foreign_keys = ON";
        cmd.ExecuteNonQuery();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            // The shared connection may already be closed by host disposal racing
            // a still-running background callback (e.g. presence timers); don't
            // let teardown noise fail an otherwise-passing test.
            try { _connection.Dispose(); } catch { /* already closed/disposed */ }
            Environment.SetEnvironmentVariable("Jwt__Issuer", null);
            Environment.SetEnvironmentVariable("Jwt__Audience", null);
            Environment.SetEnvironmentVariable("Jwt__SigningKey", null);
            Environment.SetEnvironmentVariable("ConnectionStrings__Default", null);
            Environment.SetEnvironmentVariable("Signup__MaxRequestsPerEmailPerDay", null);
            Environment.SetEnvironmentVariable("Signup__MaxRequestsPerIpPerDay", null);
            Environment.SetEnvironmentVariable("Signup__ResendCooldownSeconds", null);
            Environment.SetEnvironmentVariable("Signup__LinkTtlMinutes", null);
        }
    }
}

// Synchronous fake email queue for testing - processes emails immediately
public class FakeEmailQueue : IEmailQueue
{
    private readonly FakeEmailSender _sender;
    private readonly Channel<EmailQueueItem> _channel = Channel.CreateUnbounded<EmailQueueItem>();
    public FakeEmailQueue(FakeEmailSender sender) => _sender = sender;

    public ValueTask EnqueueAsync(EmailQueueItem item, CancellationToken ct = default)
    {
        _ = _sender.SendAsync(item.ToEmail, item.Subject, item.HtmlBody, item.TextBody, ct);
        return default;
    }

    public ChannelReader<EmailQueueItem> Reader => _channel.Reader;
}

// Simple fake email sender that captures sent emails for testing
public class FakeEmailSender : IEmailSender
{
    private readonly List<EmailMessage> _sentEmails = new();
    public IReadOnlyList<EmailMessage> SentEmails => _sentEmails;

    public Task SendAsync(string toEmail, string subject, string htmlBody, string textBody, CancellationToken ct)
    {
        _sentEmails.Add(new EmailMessage
        {
            ToEmail = toEmail,
            Subject = subject,
            HtmlBody = htmlBody,
            TextBody = textBody,
            SentAt = DateTime.UtcNow
        });
        return Task.CompletedTask;
    }

    public void Clear() => _sentEmails.Clear();
}

public class EmailMessage
{
    public string ToEmail { get; set; } = "";
    public string Subject { get; set; } = "";
    public string HtmlBody { get; set; } = "";
    public string TextBody { get; set; } = "";
    public DateTime SentAt { get; set; }
}
