using System.Collections.Concurrent;

namespace ChatRoom.Api.Services;

// Per-user sliding-window limiter for WebSocket message sends (Phase 1 item 6):
// burst 20 per 10s AND 120 per minute. Returns retry_after_seconds on denial.
public sealed class MessageSendRateLimiter
{
    private readonly ConcurrentDictionary<long, Queue<DateTime>> _actions = new();
    private readonly MessagesOptions _options;

    public MessageSendRateLimiter(MessagesOptions? options = null) =>
        _options = options ?? new MessagesOptions();

    public bool TryAcquire(long userId, DateTime now, out int retryAfterSeconds)
    {
        retryAfterSeconds = 0;
        var actions = _actions.GetOrAdd(userId, _ => new Queue<DateTime>());
        lock (actions)
        {
            while (actions.Count > 0 && now - actions.Peek() >= TimeSpan.FromSeconds(60))
                actions.Dequeue();

            var burstStart = now.AddSeconds(-_options.BurstWindowSeconds);
            var inBurst = actions.Count(t => t > burstStart);
            var oldestInBurst = actions.FirstOrDefault(t => t > burstStart);
            if (inBurst >= _options.BurstPermitLimit)
            {
                var retryAt = oldestInBurst.AddSeconds(_options.BurstWindowSeconds);
                retryAfterSeconds = Math.Max(1, (int)Math.Ceiling((retryAt - now).TotalSeconds));
                return false;
            }

            if (actions.Count >= _options.MinutePermitLimit)
            {
                var retryAt = actions.Peek().AddSeconds(60);
                retryAfterSeconds = Math.Max(1, (int)Math.Ceiling((retryAt - now).TotalSeconds));
                return false;
            }

            actions.Enqueue(now);
            return true;
        }
    }
}
