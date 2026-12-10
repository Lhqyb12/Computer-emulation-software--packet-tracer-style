using NetSim.Core.Networking;   // MacAddress, NetworkInterface

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 18: a switch's MAC address table - which address sits behind which of its ports.
//
// HOW A SWITCH USES IT:
//   - LEARN: every frame that comes in teaches the switch where its SENDER is: "this source address is behind the port the
//     frame came in on" (Learn).
//   - DECIDE: to pass a frame on, the switch looks up its DESTINATION address (Lookup): found -> send it out of that port
//     only; not found -> it does not know yet, so it sends it everywhere ("flooding").
//   - FORGET: a line that was not refreshed for the aging time is removed (a device that was switched off, or moved),
//     and so is a line whose port is off or has no cable any more.
//
// TIME: the table never reads the computer's clock - it is always told the SIMULATION time ("now"). So when the simulation
// is paused, the lines do not grow old, and the tests can move time exactly, tick by tick.
// THREADS: no lock - the table is used only on the thread that owns the network (the switch's ReceiveFrame and the screen
// both run there - see SimulationEngine).
// "sealed" = no other class can be built on this one
public sealed class MacAddressTable
{
    // The most lines a table holds by default. A real switch's table is limited by its memory too; here it also keeps a
    // flood of made-up addresses from filling the program's memory
    public const int DefaultCapacity = 1024;

    // The lines, found by their address. Dictionary = finding a line takes the same short time however many lines there
    // are ("O(1)"). MacAddress can be the key because it is a "record struct" - two equal addresses count as the same key
    private readonly Dictionary<MacAddress, MacTableEntry> _entries = [];

    // Purpose:       Builds an empty table.
    // Precondition:  receives capacity - the most lines it may hold (above 0); agingTime - how long a line lives without
    //                being refreshed (above 0).
    // Postcondition: returns nothing (a constructor). Throws ArgumentOutOfRangeException when a value is 0 or less.
    public MacAddressTable(int capacity, TimeSpan agingTime)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);   // 0 or less is not allowed
        Capacity = capacity;                                           // keep it
        AgingTime = agingTime;                                         // through the property - it checks the value
    }

    // The most lines the table may hold
    public int Capacity { get; }

    // How long a line lives without being refreshed. The switch sets it from its MacAgingTimeSeconds setting
    public TimeSpan AgingTime
    {
        get => _agingTime;
        set
        {
            // 0 or less makes no sense. "value" = the new value being set
            if (value <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(value), "The aging time must be above 0.");

            _agingTime = value;
        }
    }

    // The value behind AgingTime
    private TimeSpan _agingTime;

    // How many lines the table has right now
    public int Count => _entries.Count;

    // Purpose:       LEARN - remembers that an address sits behind a port, as of now.
    // Precondition:  receives macAddress - the SOURCE address of a frame; port - the port it came in on; now - the
    //                simulation time.
    // Postcondition: returns true when the address is in the table now (a new line, or its old line refreshed / moved to
    //                this port); false when the table is full - then the address was NOT learned (frames for it will be
    //                flooded, like for any unknown address).
    public bool Learn(MacAddress macAddress, NetworkInterface port, TimeSpan now)
    {
        ArgumentNullException.ThrowIfNull(port);   // null is not allowed

        // A NEW address and no room left? First throw away the lines that are too old - maybe that makes room
        if (!_entries.ContainsKey(macAddress) && _entries.Count >= Capacity)
        {
            RemoveExpired(now);

            // Still full - do not learn it
            if (_entries.Count >= Capacity)
                return false;
        }

        // A new line in its place: a new address is added; a known one is refreshed (new time), and moved if it now
        // comes from another port (the device was plugged into another port)
        _entries[macAddress] = new MacTableEntry(macAddress, port, now);
        return true;
    }

    // Purpose:       DECIDE - finds the port an address sits behind.
    // Precondition:  receives macAddress - the DESTINATION address of a frame; now - the simulation time.
    // Postcondition: returns the port, or null when the address is unknown. A line that is too old, or whose port is off
    //                or has no cable, is removed on the way, and counts as unknown.
    public NetworkInterface? Lookup(MacAddress macAddress, TimeSpan now)
    {
        // "TryGetValue" = is there a line for this address? true + the line in "entry", or false
        if (!_entries.TryGetValue(macAddress, out var entry))
            return null;

        // The line is no longer true - forget it
        if (!IsStillValid(entry, now))
        {
            _entries.Remove(macAddress);
            return null;
        }

        return entry.Port;
    }

    // Purpose:       Gives the lines that are still true - for the screen.
    // Precondition:  receives now - the simulation time.
    // Postcondition: returns the lines, sorted by port name and then by address. Lines that are too old, or whose port is
    //                off or has no cable, were removed first - so the screen never shows a line that is not true.
    public IReadOnlyList<MacTableEntry> GetEntries(TimeSpan now)
    {
        RemoveInvalid(now);

        // OrderBy / ThenBy = sort; the result is a new list - changing the table later does not change it
        return _entries.Values
            .OrderBy(e => e.Port.Name, StringComparer.Ordinal)
            .ThenBy(e => e.MacAddress.ToString(), StringComparer.Ordinal)
            .ToList();
    }

    // Purpose:       FORGET - removes every line that was not refreshed for the aging time.
    // Precondition:  receives now - the simulation time.
    // Postcondition: returns how many lines were removed.
    public int RemoveExpired(TimeSpan now) =>
        _entries.Values.Where(e => now - e.LastSeen >= AgingTime)   // the old lines
            .Select(e => e.MacAddress)
            .ToList()                                               // a separate list - a Dictionary can't change while it is being read
            .Count(address => _entries.Remove(address));            // remove each one, and count them

    // Purpose:       FORGET - removes every line of one port (e.g. its cable was pulled out).
    // Precondition:  receives port - one of the switch's ports.
    // Postcondition: returns how many lines were removed.
    public int RemovePort(NetworkInterface port) =>
        _entries.Values.Where(e => ReferenceEquals(e.Port, port))
            .Select(e => e.MacAddress)
            .ToList()
            .Count(address => _entries.Remove(address));

    // Purpose:       Empties the table (the "Clear table" button - like "clear mac address-table" on a real switch).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the table has no lines; the switch learns again from the next frames.
    public void Clear() => _entries.Clear();

    // Purpose:       Removes every line that is not true any more (too old, or its port is off / has no cable).
    // Precondition:  receives now - the simulation time.
    // Postcondition: returns nothing.
    private void RemoveInvalid(TimeSpan now)
    {
        var invalid = _entries.Values.Where(e => !IsStillValid(e, now)).Select(e => e.MacAddress).ToList();

        foreach (var address in invalid)
            _entries.Remove(address);
    }

    // Purpose:       Is a line still true?
    // Precondition:  receives entry - a line of the table; now - the simulation time.
    // Postcondition: returns true when it is younger than the aging time AND its port is on and has a cable.
    private bool IsStillValid(MacTableEntry entry, TimeSpan now) =>
        now - entry.LastSeen < AgingTime && entry.Port.IsEnabled && entry.Port.IsConnected;
}
