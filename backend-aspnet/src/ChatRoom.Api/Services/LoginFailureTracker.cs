using System.Collections.Concurrent;

namespace ChatRoom.Api.Services;

// Concurrency-safe, bounded in-memory tracker for failed login attempts.
// Single-instance only; state is not shared across instances.
public sealed class LoginFailureTracker
{
    private sealed class FailureState
    {
        public int Count;
        public DateTime WindowStartUtc;
        public DateTime LastAccessUtc;
    }

    private readonly ConcurrentDictionary<string, FailureState> _states = new();
    private readonly int _maxEntries;
    private readonly object _evictionLock = new();

    public LoginFailureTracker(int maxEntries = 10000)
    {
        _maxEntries = maxEntries > 0 ? maxEntries : 10000;
    }

    public int CurrentCount => _states.Count;

    public int RecordFailure(string key, TimeSpan window)
    {
        if (string.IsNullOrWhiteSpace(key))
            key = "unknown";

        var now = DateTime.UtcNow;
        var state = _states.GetOrAdd(key, _ => new FailureState
        {
            WindowStartUtc = now,
            LastAccessUtc = now,
        });

        lock (state)
        {
            if (now - state.WindowStartUtc >= window)
            {
                state.Count = 0;
                state.WindowStartUtc = now;
            }

            state.Count++;
            state.LastAccessUtc = now;
            var count = state.Count;

            EvictIfNeeded();
            return count;
        }
    }

    public int GetCount(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            key = "unknown";

        if (!_states.TryGetValue(key, out var state))
            return 0;

        lock (state)
        {
            return state.Count;
        }
    }

    public void Reset(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            key = "unknown";

        _states.TryRemove(key, out _);
    }

    private void EvictIfNeeded()
    {
        if (_states.Count <= _maxEntries)
            return;

        lock (_evictionLock)
        {
            if (_states.Count <= _maxEntries)
                return;

            var toRemove = _states
                .OrderBy(pair => pair.Value.LastAccessUtc)
                .Take(_states.Count - _maxEntries)
                .Select(pair => pair.Key)
                .ToList();

            foreach (var key in toRemove)
                _states.TryRemove(key, out _);
        }
    }
}
