using System.Globalization;            // CultureInfo - numbers read / written the same way on every computer
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // IPv4Address, SubnetMask

namespace NetSim.Core.Dhcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: a DHCP POOL - the "list of rooms" a DHCP server hands out in ONE network: the network itself, the addresses
// it must NOT hand out (the router, a printer - typed by hand), and the settings every client gets with its address
// (gateway, DNS, lease time). Like Cisco's "ip dhcp pool".
// It is part of the router's settings, so it is saved with the project.
// "sealed record" = a small class that only holds values. Private constructor - use Create, which checks them
public sealed record DhcpPool
{
    // The shortest and longest lease a pool may give (1 minute - short enough to watch renewals in the window - up to a year)
    public static readonly TimeSpan MinLeaseTime = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaxLeaseTime = TimeSpan.FromDays(365);

    // The lease time a new pool gets by default - one day, like Cisco
    public static readonly TimeSpan DefaultLeaseTime = TimeSpan.FromDays(1);

    // Purpose:       Builds a pool from values that were already checked.
    // Precondition:  receives all the values.
    // Postcondition: returns nothing (a constructor).
    private DhcpPool(string name, IPv4Address network, SubnetMask mask, IPv4Address? gateway, IPv4Address? dns,
        IPv4Address? excludedFrom, IPv4Address? excludedTo, TimeSpan leaseTime)
    {
        Name = name;
        Network = network;
        Mask = mask;
        Gateway = gateway;
        Dns = dns;
        ExcludedFrom = excludedFrom;
        ExcludedTo = excludedTo;
        LeaseTime = leaseTime;
    }

    public string Name { get; }               // e.g. "Room10" - letters, digits, "-" and "_"
    public IPv4Address Network { get; }       // e.g. 192.168.10.0 - "clean" (its host part is all zeros)
    public SubnetMask Mask { get; }           // e.g. 255.255.255.0
    public IPv4Address? Gateway { get; }      // the default gateway every client gets, or null for none
    public IPv4Address? Dns { get; }          // the DNS server every client gets, or null (used from step 24)
    public IPv4Address? ExcludedFrom { get; } // the first address NOT to hand out, or null for none
    public IPv4Address? ExcludedTo { get; }   // the last one (the range includes both ends)
    public TimeSpan LeaseTime { get; }        // how long an address belongs to a client

    // Purpose:       Checks the values and builds a pool.
    // Precondition:  receives the values as typed; excludedFrom and excludedTo both given, or both null.
    // Postcondition: returns the pool. Throws DomainException, with a clear reason, when: the name is empty / too long /
    //                has other characters; the network has bits outside the mask; the mask leaves no room for clients
    //                (/31, /32); the gateway or an excluded address is not in the network; only one end of the excluded
    //                range was given, or it goes backwards; the lease time is outside 1 minute - 365 days.
    public static DhcpPool Create(string? name, IPv4Address network, SubnetMask mask, IPv4Address? gateway, IPv4Address? dns,
        IPv4Address? excludedFrom, IPv4Address? excludedTo, TimeSpan leaseTime)
    {
        var trimmed = (name ?? string.Empty).Trim();

        // The name is saved inside a text with "|" and ";" - so only simple characters
        if (trimmed.Length is 0 or > 32 || !trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new DomainException("A pool name is 1-32 letters, digits, \"-\" or \"_\", e.g. Room10.");

        if (mask.NetworkOf(network) != network)
            throw new DomainException($"{network}/{mask.PrefixLength} is not a network address - with this mask the network is {mask.NetworkOf(network)}.");

        if (mask.PrefixLength > 30)
            throw new DomainException("A pool needs room for clients - use a mask of /30 or shorter (e.g. 255.255.255.0).");

        // A gateway / excluded address outside the network would be a typing mistake
        if (gateway is { } gw && !mask.SameNetwork(network, gw))
            throw new DomainException($"The gateway {gw} is not in the network {network}/{mask.PrefixLength}.");

        if ((excludedFrom is null) != (excludedTo is null))
            throw new DomainException("Give both ends of the excluded range (from and to), or neither.");

        if (excludedFrom is { } from && excludedTo is { } to)
        {
            if (!mask.SameNetwork(network, from) || !mask.SameNetwork(network, to))
                throw new DomainException($"The excluded addresses must be in the network {network}/{mask.PrefixLength}.");

            if (from.Value > to.Value)
                throw new DomainException("The excluded range goes backwards - \"from\" must be the smaller address.");
        }

        if (leaseTime < MinLeaseTime || leaseTime > MaxLeaseTime)
            throw new DomainException("The lease time must be from 1 minute to 365 days.");

        return new DhcpPool(trimmed, network, mask, gateway, dns, excludedFrom, excludedTo, leaseTime);
    }

    // Purpose:       Is an address in this pool's network?
    // Precondition:  receives address.
    // Postcondition: returns true when its network part is the pool's network.
    public bool Contains(IPv4Address address) => Mask.NetworkOf(address) == Network;

    // Purpose:       Is an address one the pool must NOT hand out?
    // Precondition:  receives address.
    // Postcondition: returns true when it is inside the excluded range (both ends included).
    public bool IsExcluded(IPv4Address address) =>
        ExcludedFrom is { } from && ExcludedTo is { } to && address.Value >= from.Value && address.Value <= to.Value;

    // Purpose:       Gives, in order, every address the pool may hand out: from the network address + 1 up to the
    //                broadcast address - 1, without the excluded range.
    // Precondition:  receives nothing.
    // Postcondition: returns them one by one ("yield return" = hands out the next one only when asked - a /16 network
    //                is never put into one big list).
    public IEnumerable<IPv4Address> Candidates()
    {
        var first = Network.Value + 1;                    // after the network's own address
        var last = Network.Value | ~Mask.Value;           // the broadcast address ("|" = bitwise OR - all host bits 1)
        for (var value = first; value < last; value++)    // "<" = the broadcast address itself is never handed out
        {
            var address = new IPv4Address(value);
            if (!IsExcluded(address))
                yield return address;
        }
    }

    // Purpose:       Writes the pool as a short text for the saved settings.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "Room10|192.168.10.0/24|192.168.10.1||192.168.10.1-192.168.10.9|86400" (empty parts =
    //                none).
    public string ToSettingsText() => string.Join("|",
        Name,
        $"{Network}/{Mask.PrefixLength.ToString(CultureInfo.InvariantCulture)}",
        Gateway?.ToString() ?? "",
        Dns?.ToString() ?? "",
        ExcludedFrom is { } from && ExcludedTo is { } to ? $"{from}-{to}" : "",
        ((long)LeaseTime.TotalSeconds).ToString(CultureInfo.InvariantCulture));

    // Purpose:       Reads a pool back from its saved text (ToSettingsText).
    // Precondition:  receives text.
    // Postcondition: returns true and the pool in "pool" when the text is valid; false (and null) otherwise - a damaged
    //                saved value is skipped, never a crash.
    public static bool TryParseSettingsText(string? text, out DhcpPool? pool)
    {
        pool = null;
        var parts = text?.Split('|');
        if (parts is not { Length: 6 })
            return false;

        try
        {
            var networkParts = parts[1].Split('/');
            var excluded = parts[4].Split('-', StringSplitOptions.RemoveEmptyEntries);

            pool = Create(
                parts[0],
                IPv4Address.Parse(networkParts[0]),
                SubnetMask.FromPrefixLength(int.Parse(networkParts[1], CultureInfo.InvariantCulture)),
                parts[2].Length == 0 ? null : IPv4Address.Parse(parts[2]),
                parts[3].Length == 0 ? null : IPv4Address.Parse(parts[3]),
                excluded.Length == 2 ? IPv4Address.Parse(excluded[0]) : null,
                excluded.Length == 2 ? IPv4Address.Parse(excluded[1]) : null,
                TimeSpan.FromSeconds(long.Parse(parts[5], CultureInfo.InvariantCulture)));
            return true;
        }
        catch (Exception ex) when (ex is DomainException or FormatException or OverflowException or IndexOutOfRangeException)
        {
            pool = null;   // a damaged part - skip the whole pool
            return false;
        }
    }
}
