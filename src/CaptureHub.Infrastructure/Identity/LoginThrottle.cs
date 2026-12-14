using System.Collections.Concurrent;
using NodaTime;

namespace CaptureHub.Infrastructure.Identity;

/// <summary>
/// In-memory brute-force limiter keyed by normalized username (or any caller-chosen key). It treats existing and
/// unknown usernames identically, so lockout cannot be used to discover which usernames exist. Each attempt is
/// counted when it begins, so concurrent guesses cannot slip past the limit. The persistent per-user lockout in
/// Identity is a second layer that survives restarts.
/// </summary>
public sealed class LoginThrottle(IClock clock, int maxAttempts, Duration window)
{
    private const int MaxEntries = 10_000;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Tracked keys (diagnostics and tests).</summary>
    public int Count => _entries.Count;

    private sealed record Entry(int Count, Instant WindowStart, Instant? LockedUntil);

    /// <summary>Reserves an attempt. False means the key is locked and says how long to wait.</summary>
    public bool TryBegin(string key, out TimeSpan retryAfter)
    {
        var now = clock.GetCurrentInstant();
        PurgeIfLarge(now);

        var denied = Duration.Zero;
        _entries.AddOrUpdate(
            key,
            _ => new Entry(1, now, maxAttempts <= 1 ? now + window : null),
            (_, existing) =>
            {
                denied = Duration.Zero;
                if (existing.LockedUntil is { } until)
                {
                    if (until > now)
                    {
                        denied = until - now;
                        return existing;
                    }

                    return new Entry(1, now, maxAttempts <= 1 ? now + window : null);
                }

                var fresh = now - existing.WindowStart >= window ? new Entry(0, now, null) : existing;
                var count = fresh.Count + 1;
                return fresh with { Count = count, LockedUntil = count >= maxAttempts ? now + window : null };
            });

        retryAfter = denied > Duration.Zero ? denied.ToTimeSpan() : TimeSpan.Zero;
        return denied == Duration.Zero;
    }

    /// <summary>A successful authentication clears the key.</summary>
    public void Succeeded(string key) => _entries.TryRemove(key, out _);

    private void PurgeIfLarge(Instant now)
    {
        if (_entries.Count < MaxEntries)
        {
            return;
        }

        foreach (var pair in _entries)
        {
            var expired = pair.Value.LockedUntil is { } until ? until <= now : now - pair.Value.WindowStart >= window;
            if (expired)
            {
                _entries.TryRemove(pair.Key, out _);
            }
        }

        // Still full of live entries: refuse to grow without bound by dropping the oldest windows.
        if (_entries.Count >= MaxEntries)
        {
            foreach (var key in _entries.OrderBy(p => p.Value.WindowStart).Take(MaxEntries / 10).Select(p => p.Key).ToList())
            {
                _entries.TryRemove(key, out _);
            }
        }
    }
}
