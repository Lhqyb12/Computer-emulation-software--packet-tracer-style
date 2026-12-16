using NetSim.Core.Networking;   // IPv4Address, MacAddress, NetworkInterface

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 19: a device's ARP table - which MAC address belongs to which IP address. It is the device's MEMORY of the ARP
// answers it got, so it does not have to ask the whole network again before every message.
// It works like the switch's MAC address table (step 18): lines are learned, found by their key, and forgotten when they
// are too old or their port is off / has no cable. The key here is the IP address (there it was the MAC address).
// TIME: always the SIMULATION time ("now") - it stands still while the simulation is paused.
// THREADS: no lock - used only on the thread that owns the network (the UI thread), like the MAC table.
// "sealed" = no other class can be built on this one
public sealed class ArpCache
{
    // The most lines a table holds by default. A device on a local network talks to few others - 256 is plenty
    public const int DefaultCapacity = 256;

    // How long a line lives by default: 300 seconds (5 minutes) of simulation time, like the switch's MAC table.
    // (Real systems differ: Windows keeps a line for tens of seconds, a Cisco router for 4 hours)
    public const int DefaultAgingTimeSeconds = 300;

    // The lines, found by their IP address. IPv4Address is a "record struct", so two equal addresses are the same key
    private readonly Dictionary<IPv4Address, ArpCacheEntry> _entries = [];

    // Purpose:       Builds an empty table.
    // Precondition:  receives capacity - the most lines (above 0); agingTime - how long a line lives (above 0).
    // Postcondition: returns nothing (a constructor). Throws ArgumentOutOfRangeException when a value is 0 or less.
    public ArpCache(int capacity, TimeSpan agingTime)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);   // 0 or less is not allowed
        Capacity = capacity;
        AgingTime = agingTime;                                         // through the property - it checks the value
    }

    // The most lines the table may hold
    public int Capacity { get; }

    // How long a line lives without being refreshed
    public TimeSpan AgingTime
    {
        get => _agingTime;
        set
        {
            // 0 or less makes no sense. "value" = the new value being set
            if (value <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(value), "The ARP aging time must be above 0.");

            _agingTime = value;
        }
    }

    // The value behind AgingTime
    private TimeSpan _agingTime;

    // How many lines the table has right now
    public int Count => _entries.Count;

    // Purpose:       Remembers that an IP address belongs to a MAC address, reached through a port, as of now.
    // Precondition:  receives ipAddress, macAddress - the pair learned from an ARP message; port - this device's port the
    //                message came in on; now - the simulation time.
    // Postcondition: returns nothing. The pair is in the table (a new line, or its old line refreshed). When the table is
    //                full, the lines that are too old are removed first; if it is STILL full, the OLDEST line makes room
    //                (a device must always be able to learn the address it is talking to right now).
    public void Learn(IPv4Address ipAddress, MacAddress macAddress, NetworkInterface port, TimeSpan now)
    {
        ArgumentNullException.ThrowIfNull(port);   // null is not allowed

        // A NEW address and no room left?
        if (!_entries.ContainsKey(ipAddress) && _entries.Count >= Capacity)
        {
            RemoveExpired(now);   // first, the lines that are too old

            // Still full - forget the oldest line. MinBy = the line with the smallest LearnedAt
            if (_entries.Count >= Capacity)
                _entries.Remove(_entries.Values.MinBy(e => e.LearnedAt)!.IpAddress);
        }

        // A new line in its place: a new address is added; a known one is refreshed (and its MAC / port updated)
        _entries[ipAddress] = new ArpCacheEntry(ipAddress, macAddress, port, now);
    }

    // Purpose:       Finds the line of an IP address.
    // Precondition:  receives ipAddress; now - the simulation time.
    // Postcondition: returns the line, or null when the address is unknown. A line that is too old, or whose port is off
    //                or has no cable, is removed on the way, and counts as unknown.
    public ArpCacheEntry? Lookup(IPv4Address ipAddress, TimeSpan now)
    {
        // "TryGetValue" = is there a line for this address? true + the line in "entry", or false
        if (!_entries.TryGetValue(ipAddress, out var entry))
            return null;

        // The line is no longer true - forget it
        if (!IsStillValid(entry, now))
        {
            _entries.Remove(ipAddress);
            return null;
        }

        return entry;
    }

    // Purpose:       Gives the lines that are still true - for the screen.
    // Precondition:  receives now - the simulation time.
    // Postcondition: returns the lines, sorted by IP address. Lines that are too old, or whose port is off or has no cable,
    //                were removed first - so the screen never shows a line that is not true.
    public IReadOnlyList<ArpCacheEntry> GetEntries(TimeSpan now)
    {
        // The lines that are not true any more - into a separate list first (a Dictionary can't change while it is read)
        var invalid = _entries.Values.Where(e => !IsStillValid(e, now)).Select(e => e.IpAddress).ToList();
        foreach (var address in invalid)
            _entries.Remove(address);

        // Sorted by the address as a NUMBER (Value), so 192.168.1.9 comes before 192.168.1.10
        return _entries.Values.OrderBy(e => e.IpAddress.Value).ToList();
    }

    // Purpose:       Removes every line that was not refreshed for the aging time.
    // Precondition:  receives now - the simulation time.
    // Postcondition: returns how many lines were removed.
    public int RemoveExpired(TimeSpan now) =>
        _entries.Values.Where(e => now - e.LearnedAt >= AgingTime)
            .Select(e => e.IpAddress)
            .ToList()                                      // a separate list - a Dictionary can't change while it is read
            .Count(address => _entries.Remove(address));   // remove each one, and count them

    // Purpose:       Empties the table (the "Clear table" button - like "arp -d" on Windows, "clear arp" on a router).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the table has no lines; the device asks again before its next message.
    public void Clear() => _entries.Clear();

    // Purpose:       Step 22.2 - forgets every line learned on one port (e.g. a subinterface that was removed).
    // Precondition:  receives port.
    // Postcondition: returns how many lines were removed.
    public int RemovePort(NetworkInterface port) =>
        _entries.Values.Where(e => ReferenceEquals(e.Port, port))
            .Select(e => e.IpAddress)
            .ToList()                                      // a separate list - a Dictionary can't change while it is read
            .Count(address => _entries.Remove(address));   // remove each one, and count them

    // Purpose:       Is a line still true?
    // Precondition:  receives entry - a line of the table; now - the simulation time.
    // Postcondition: returns true when it is younger than the aging time AND its port is on and has a cable.
    private bool IsStillValid(ArpCacheEntry entry, TimeSpan now) =>
        now - entry.LearnedAt < AgingTime && entry.Port.IsEnabled && entry.Port.IsConnected;
}
