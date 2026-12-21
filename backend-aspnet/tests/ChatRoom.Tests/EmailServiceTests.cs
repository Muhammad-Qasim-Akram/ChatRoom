using ChatRoom.Api.Services;
using Microsoft.Extensions.Logging;

namespace ChatRoom.Tests;

public sealed class EmailServiceTests
{
    [Fact]
    public async Task ConsoleEmailSenderDoesNotLogEmailBodiesOrActionLinks()
    {
        var logger = new CapturingLogger<ConsoleEmailSender>();
        var sender = new ConsoleEmailSender(logger);
        const string actionLink = "https://example.test/complete-signup#token=sentinel-secret";

        await sender.SendAsync(
            "person@example.test",
            "Complete your signup",
            $"<a href=\"{actionLink}\">Complete</a>",
            actionLink,
            CancellationToken.None);

        var logged = string.Join("\n", logger.Messages);
        Assert.DoesNotContain("sentinel-secret", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("complete-signup#token=", logged, StringComparison.Ordinal);
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
