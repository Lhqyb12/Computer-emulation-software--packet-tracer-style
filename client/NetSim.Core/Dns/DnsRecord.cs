using System.Globalization;            // CultureInfo
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Networking;          // IPv4Address

namespace NetSim.Core.Dns;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 24: one A RECORD of a DNS server - "this name belongs to this address" - and how long a PC may remember the
// answer ("Remember for" - in real DNS it is called TTL, but that is a different TTL from an IP packet's).
// It is part of the server's settings, so it is saved with the project.
// "sealed record" = a small class that only holds values. Private constructor - use Create, which checks them
public sealed record DnsRecord
{
    // The shortest / longest time a PC may remember an answer, and the default (5 minutes)
    public static readonly TimeSpan MinRememberFor = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxRememberFor = TimeSpan.FromDays(1);
    public static readonly TimeSpan DefaultRememberFor = TimeSpan.FromMinutes(5);

    // Purpose:       Builds a record from values that were already checked.
    // Precondition:  receives name (lower case), address, rememberFor.
    // Postcondition: returns nothing (a constructor).
    private DnsRecord(string name, IPv4Address address, TimeSpan rememberFor)
    {
        Name = name;
        Address = address;
        RememberFor = rememberFor;
    }

    public string Name { get; }              // e.g. "grades.school" - always lower case
    public IPv4Address Address { get; }      // e.g. 192.168.10.50
    public TimeSpan RememberFor { get; }     // how long a PC keeps the answer in its DNS cache

    // Purpose:       Checks the values and builds a record.
    // Precondition:  receives name - as typed; address; rememberFor.
    // Postcondition: returns the record (its name in lower case). Throws DomainException, with a clear reason, when the
    //                name is not valid, the address is not one device's address (0.0.0.0, 255.255.255.255, multicast,
    //                loopback), or rememberFor is outside 10 seconds - 1 day.
    public static DnsRecord Create(string? name, IPv4Address address, TimeSpan rememberFor)
    {
        var normalized = DnsName.Normalize(name);

        if (address.IsUnspecified || address.IsLimitedBroadcast || address.IsMulticast || address.IsLoopback)
            throw new DomainException($"{address} can't be the address of a name - type the address of one device.");

        if (rememberFor < MinRememberFor || rememberFor > MaxRememberFor)
            throw new DomainException("\"Remember for\" must be from 10 seconds to 1 day.");

        return new DnsRecord(normalized, address, rememberFor);
    }

    // Purpose:       Writes the record as a short text for the saved settings.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "grades.school>192.168.10.50>300".
    public string ToSettingsText() =>
        $"{Name}>{Address}>{((long)RememberFor.TotalSeconds).ToString(CultureInfo.InvariantCulture)}";

    // Purpose:       Reads a record back from its saved text (ToSettingsText).
    // Precondition:  receives text.
    // Postcondition: returns true and the record when the text is valid; false (and null) otherwise - never a crash.
    public static bool TryParseSettingsText(string? text, out DnsRecord? record)
    {
        record = null;
        var parts = text?.Split('>');
        if (parts is not { Length: 3 } ||
            !IPv4Address.TryParse(parts[1], out var address) ||
            !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            return false;

        try
        {
            record = Create(parts[0], address, TimeSpan.FromSeconds(seconds));
            return true;
        }
        catch (DomainException)
        {
            return false;   // the values do not make a valid record
        }
    }
}
