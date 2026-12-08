using System.Collections.Concurrent;   // ConcurrentDictionary - a dictionary many threads may change at once

namespace NetSim.Server.Services;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 16.4: stops password guessing ("brute force"). It counts failed sign-ins in two ways at once:
//   1) per ACCOUNT + ADDRESS (email + IP): 5 failures within 5 minutes -> that pair is locked for 5 minutes.
//      Counting the pair (and not the account alone) means an attacker on another computer can't lock the REAL user
//      out of her own account just by typing wrong passwords for it.
//   2) per ADDRESS alone (IP): 20 failures within 5 minutes, on any emails -> that address is locked for 5 minutes.
//      This stops one computer from trying a few passwords on MANY different accounts ("password spraying").
// While locked, even the RIGHT password is refused - otherwise the attacker would simply keep guessing until it works.
// One object for the whole server (Singleton): every request must see the same counts. The counts live in memory,
// so a restart of the server clears them - a known, accepted limit (an attacker can't restart our server).
public sealed class LoginThrottle
{
    // Failed sign-ins allowed for one email from one address, inside one window
    public const int MaxFailuresPerAccount = 5;

    // Failed sign-ins allowed from one address on any emails, inside one window
    public const int MaxFailuresPerIp = 20;

    // The window in which failures are counted, and also how long a lock lasts
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    // Above this many entries, old ones are cleaned away - so someone trying thousands of made-up emails can't make
    // the dictionary (and the server's memory) grow forever
    private const int CleanupThreshold = 10_000;

    // One counter for one key ("acct:email|ip" or "ip:address").
    // Its fields are changed only inside "lock (entry)", so two requests at the same moment can't mix their changes
    private sealed class Entry
    {
        public int Failures;                 // failures counted in the current window
        public DateTime WindowStartUtc;      // when the current window started
        public DateTime? LockedUntilUtc;     // locked until this time, or null = not locked
    }

    // key -> its counter. ConcurrentDictionary: requests of many clients read and add keys at the same moment
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    // Where "now" comes from. TimeProvider.System in the server; the tests give a fake clock they can move forward,
    // so they can check "after 5 minutes it opens again" without really waiting 5 minutes
    private readonly TimeProvider _time;

    // Purpose:       Builds the throttle.
    // Precondition:  receives time - the clock to use (TimeProvider.System in the server; given by the DI container).
    // Postcondition: returns nothing (a constructor) - no counts yet.
    public LoginThrottle(TimeProvider time)
    {
        _time = time;   // keep the clock
    }

    // Purpose:       Says whether sign-in is locked right now for this email from this address.
    // Precondition:  receives email - what was typed (may be null or empty); ip - the client's address (may be null).
    // Postcondition: returns how long the lock still lasts, or null when sign-in is allowed. Changes nothing.
    public TimeSpan? GetRemainingLock(string? email, string? ip)
    {
        // The current time, once
        DateTime now = _time.GetUtcNow().UtcDateTime;

        // Locked as a pair (this email from this address), or as an address? When only one is locked, that one;
        // when both are, the longer of the two
        TimeSpan? account = RemainingLock(AccountKey(email, ip), now);
        TimeSpan? address = RemainingLock(IpKey(ip), now);
        if (account is null) return address;
        if (address is null) return account;
        return account > address ? account : address;
    }

    // Purpose:       Counts one failed sign-in, for the pair and for the address.
    // Precondition:  receives email, ip - as in GetRemainingLock.
    // Postcondition: returns true when THIS failure started a new lock (for the security log); false otherwise.
    public bool RecordFailure(string? email, string? ip)
    {
        // The current time, once
        DateTime now = _time.GetUtcNow().UtcDateTime;

        // Count it in both places. "|" (not "||") = run BOTH, even when the first one already returned true
        bool locked = CountFailure(AccountKey(email, ip), MaxFailuresPerAccount, now)
                    | CountFailure(IpKey(ip), MaxFailuresPerIp, now);

        // Too many keys - clean away the ones nobody needs any more
        if (_entries.Count > CleanupThreshold)
            RemoveStale(now);

        return locked;
    }

    // Purpose:       Forgets the failures of this email from this address, after a successful sign-in.
    // Precondition:  receives email, ip - as in GetRemainingLock. Called only after the password was proven right.
    // Postcondition: returns nothing - the pair starts counting from zero. The ADDRESS count is kept on purpose: one
    //                good password must not wipe out the failures the same computer made on other accounts.
    public void RecordSuccess(string? email, string? ip)
    {
        _entries.TryRemove(AccountKey(email, ip), out _);   // "out _" = we don't need the removed value
    }

    // Purpose:       Counts one failure for one key, and locks it when it reaches the limit.
    // Precondition:  receives key - the counter's key; max - its limit; now - the current time.
    // Postcondition: returns true when this failure started a lock; false otherwise.
    private bool CountFailure(string key, int max, DateTime now)
    {
        // The counter of this key - an existing one, or a new one ("GetOrAdd" = both in one safe step)
        Entry entry = _entries.GetOrAdd(key, _ => new Entry { WindowStartUtc = now });

        // "lock" = only one thread at a time may run this block for THIS entry. Without it, two failures at the same
        // moment could both read "4", both write "5", and the 6th guess would sneak through
        lock (entry)
        {
            // Already locked - nothing more to count
            if (entry.LockedUntilUtc is { } until && until > now)
                return false;

            // The window is over (or a lock just ended) - start a new window from zero
            if (now - entry.WindowStartUtc > Window || entry.LockedUntilUtc is not null)
            {
                entry.Failures = 0;
                entry.WindowStartUtc = now;
                entry.LockedUntilUtc = null;
            }

            // One more failure
            entry.Failures++;

            // Reached the limit -> lock it for one window
            if (entry.Failures >= max)
            {
                entry.LockedUntilUtc = now + Window;
                return true;
            }

            // Not locked (yet)
            return false;
        }
    }

    // Purpose:       Says how long one key is still locked.
    // Precondition:  receives key; now - the current time.
    // Postcondition: returns the time left, or null when it is not locked (or has no counter at all).
    private TimeSpan? RemainingLock(string key, DateTime now)
    {
        // No counter for this key - never failed
        if (!_entries.TryGetValue(key, out Entry? entry))
            return null;

        // Read it under the same lock its changes use
        lock (entry)
        {
            return entry.LockedUntilUtc is { } until && until > now ? until - now : null;
        }
    }

    // Purpose:       Removes counters that no longer matter: not locked, and their window is over.
    // Precondition:  receives now - the current time.
    // Postcondition: returns nothing - only counters that would start from zero anyway are gone.
    private void RemoveStale(DateTime now)
    {
        // Go over a snapshot of the dictionary (safe even while other threads change it)
        foreach (var pair in _entries)
        {
            lock (pair.Value)
            {
                bool lockOver = pair.Value.LockedUntilUtc is not { } until || until <= now;   // not locked any more
                bool windowOver = now - pair.Value.WindowStartUtc > Window;                   // its window ended
                if (lockOver && windowOver)
                    _entries.TryRemove(pair.Key, out _);
            }
        }
    }

    // Purpose:       Builds the key of an email + address pair.
    // Precondition:  receives email, ip (each may be null).
    // Postcondition: returns e.g. "acct:lea@example.com|127.0.0.1". The email is trimmed and in small letters, so
    //                "Lea@Example.com " and "lea@example.com" count as the same account.
    private static string AccountKey(string? email, string? ip) =>
        $"acct:{(email ?? string.Empty).Trim().ToLowerInvariant()}|{ip ?? "unknown"}";

    // Purpose:       Builds the key of an address.
    // Precondition:  receives ip (may be null).
    // Postcondition: returns e.g. "ip:127.0.0.1".
    private static string IpKey(string? ip) => $"ip:{ip ?? "unknown"}";
}
