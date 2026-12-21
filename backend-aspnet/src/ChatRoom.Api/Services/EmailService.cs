using Microsoft.Extensions.Options;
using System.Net.Mail;

namespace ChatRoom.Api.Services;

public interface IEmailSender
{
    Task SendAsync(string toEmail, string subject, string htmlBody, string textBody, CancellationToken ct);
}

public class EmailOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string From { get; set; } = "";
    public bool UseSsl { get; set; } = true;
}

public class SmtpEmailSender : IEmailSender
{
    private readonly EmailOptions _options;
    private readonly ILogger<SmtpEmailSender> _logger;

    public SmtpEmailSender(IOptions<EmailOptions> options, ILogger<SmtpEmailSender> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task SendAsync(string toEmail, string subject, string htmlBody, string textBody, CancellationToken ct)
    {
        using var message = new MailMessage();
        message.From = new MailAddress(_options.From, "ChatRoom");
        message.To.Add(toEmail);
        message.Subject = subject;
        message.Body = htmlBody;
        message.IsBodyHtml = true;

        var plainView = AlternateView.CreateAlternateViewFromString(textBody, null, "text/plain");
        var htmlView = AlternateView.CreateAlternateViewFromString(htmlBody, null, "text/html");
        message.AlternateViews.Add(plainView);
        message.AlternateViews.Add(htmlView);

        using var client = new SmtpClient(_options.Host, _options.Port)
        {
            Credentials = new System.Net.NetworkCredential(_options.User, _options.Password),
            EnableSsl = _options.UseSsl,
        };

        await client.SendMailAsync(message, ct);
        _logger.LogInformation("Email sent to {Email} with subject: {Subject}", toEmail, subject);
    }
}

public class ConsoleEmailSender : IEmailSender
{
    private readonly ILogger<ConsoleEmailSender> _logger;

    public ConsoleEmailSender(ILogger<ConsoleEmailSender> logger)
    {
        _logger = logger;
    }

    public Task SendAsync(string toEmail, string subject, string htmlBody, string textBody, CancellationToken ct)
    {
        // Email bodies can contain live account-action URLs and one-time tokens.
        // Keep console delivery metadata useful without writing those secrets to logs.
        _logger.LogInformation("Console email queued for {Email} with subject: {Subject}", toEmail, subject);
        return Task.CompletedTask;
    }
}
