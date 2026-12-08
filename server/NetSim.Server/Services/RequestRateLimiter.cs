using System.Collections.Concurrent;   // ConcurrentDictionary - a dictionary many threads may change at once

namespace NetSim.Server.Services;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 16.5: a general "at most N times per time window" counter, for actions that must not be repeated without end:
//   - asking for a password reset code / a new verification code: every request sends an email AND gives a fresh code
//     with fresh guesses, so without a limit someone could flood a victim's mailbox, or keep asking for new codes and
//     guess each one 5 times, forever;
//   - joining a class: a join code is 6 characters, and without a limit someone could just try codes until one fits.
// Each caller chooses its own key (e.g. "reset-email:lea@x.com") and its own limit.
// One object for the whole server (Singleton), so every request sees the same counts. The counts live in memory (a
// restart clears them) - the same accepted limit as LoginThrottle (step 16.4).
public sealed class RequestRateLimiter
{
    // Above this many keys, keys whose window is over are cleaned away - so made-up keys can't grow memory forever
    private const int CleanupThreshold = 10_000;

    // One counter: how many times in the current window, and when the window started.
    // Changed only inside "lock (counter)", so two requests at the same moment can't mix their changes
    private sealed class Counter
    {
        public int Count;                  // uses in the current window
        public DateTime WindowStartUtc;    // when the current window started
        public TimeSpan Window;            // how long this key's window is
    }

    // key -> its counter. ConcurrentDictionary: requests of many clients read and add keys at the same moment
    private readonly ConcurrentDictionary<string, Counter> _counters = new();

    // Where "now" comes from - the real clock in the server, a fake one in the tests (like LoginThrottle)
    private readonly TimeProvider _time;

    // Purpose:       Builds the limiter.
    // Precondition:  receives time - the clock to use (given by the DI container).
    // Postcondition: returns nothing (a constructor) - no counts yet.
    public RequestRateLimiter(TimeProvider time)
    {
        _time = time;   // keep the clock
    }

    // Purpose:       Uses up one of the allowed times for this key, if any is left.
    // Precondition:  receives key - what is counted (e.g. "reset-ip:10.0.0.1"); max - how many times are allowed in one
    //                window (1 or more); window - how long one window is.
    // Postcondition: returns true when the action is allowed (and it was counted); false when the key already used all
    //                its times in this window (nothing was counted). A new window starts after the old one is over.
    public bool TryAcquire(string key, int max, TimeSpan window)
    {
        // The current time, once
        DateTime now = _time.GetUtcNow().UtcDateTime;

        // The counter of this key - an existing one, or a new one ("GetOrAdd" = both in one safe step)
        Counter counter = _counters.GetOrAdd(key, _ => new Counter { WindowStartUtc = now, Window = window });

        // "lock" = only one thread at a time may run this block for THIS counter (see LoginThrottle for why)
        bool allowed;
        lock (counter)
        {
            // The window is over - start a new one from zero
            if (now - counter.WindowStartUtc >= counter.Window)
            {
                counter.Count = 0;
                counter.WindowStartUtc = now;
                counter.Window = window;
            }

            // Room left in this window? Then count this use
            allowed = counter.Count < max;
            if (allowed)
                counter.Count++;
        }

        // Too many keys - clean away the ones whose window is over
        if (_counters.Count > CleanupThreshold)
            RemoveStale(now);

        return allowed;
    }

    // Purpose:       Removes counters whose window is over (they would start from zero anyway).
    // Precondition:  receives now - the current time.
    // Postcondition: returns nothing.
    private void RemoveStale(DateTime now)
    {
        // Go over a snapshot of the dictionary (safe even while other threads change it)
        foreach (var pair in _counters)
        {
            lock (pair.Value)
            {
                if (now - pair.Value.WindowStartUtc >= pair.Value.Window)
                    _counters.TryRemove(pair.Key, out _);
            }
        }
    }

    // Purpose:       Builds the email part of a key the same way everywhere: trimmed, in small letters.
    // Precondition:  receives email (may be null).
    // Postcondition: returns e.g. "lea@example.com" - so "Lea@Example.com " and "lea@example.com" share one count.
    public static string Normalize(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();
}
