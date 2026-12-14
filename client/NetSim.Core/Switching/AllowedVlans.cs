using System.Globalization;            // CultureInfo - numbers read / written the same way on every computer
using NetSim.Core.Common.Exceptions;   // DomainException

namespace NetSim.Core.Switching;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 22: which VLANs a trunk port lets through - ALL of them (the default, like on Cisco), or a list such as
// "10,20,30-40". A frame of a VLAN that is not in it is dropped at the trunk.
// "sealed" = no other class can be built on this one. It can't change after it is made (only "get")
public sealed class AllowedVlans
{
    // The VLANs in the list (empty when AllowsAll). SortedSet = no repeats, always in order
    private readonly SortedSet<int> _ids;

    // Purpose:       Builds the value. Private - use All or Parse.
    // Precondition:  receives allowsAll; ids - the VLANs (ignored when allowsAll).
    // Postcondition: returns nothing (a constructor).
    private AllowedVlans(bool allowsAll, IEnumerable<int> ids)
    {
        AllowsAll = allowsAll;
        _ids = new SortedSet<int>(allowsAll ? [] : ids);
    }

    // "All VLANs" - the default of every trunk. "static readonly" = made once, shared
    public static readonly AllowedVlans All = new(true, []);

    // true = every VLAN may cross the trunk
    public bool AllowsAll { get; }

    // Purpose:       May a VLAN cross the trunk?
    // Precondition:  receives vlan - a VLAN number.
    // Postcondition: returns true when all VLANs are allowed, or it is in the list.
    public bool Contains(int vlan) => AllowsAll || _ids.Contains(vlan);

    // Purpose:       Reads a list as the user types it.
    // Precondition:  receives text - "all" (or empty), or numbers and ranges with commas, e.g. "10,20,30-40".
    // Postcondition: returns the value. Throws DomainException, with a clear reason, when a part is not a VLAN number or
    //                range (e.g. "abc", "5000", "40-30").
    public static AllowedVlans Parse(string? text)
    {
        var trimmed = (text ?? string.Empty).Trim();

        // Nothing, or the word "all" -> every VLAN
        if (trimmed.Length == 0 || trimmed.Equals("all", StringComparison.OrdinalIgnoreCase))
            return All;

        var ids = new List<int>();

        // "10,20,30-40" -> "10", "20", "30-40". "RemoveEmptyEntries" = "10,,20" is fine
        foreach (var rawPart in trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = rawPart.Trim();
            var dash = part.IndexOf('-');   // -1 = a single number

            if (dash < 0)
            {
                var id = ReadNumber(part);
                ids.Add(id);
            }
            else
            {
                // A range "first-last": both numbers, and first <= last
                var first = ReadNumber(part[..dash]);
                var last = ReadNumber(part[(dash + 1)..]);
                if (first > last)
                    throw new DomainException($"\"{part}\" is not a range - the first number must be the smaller one.");

                for (var id = first; id <= last; id++)
                    ids.Add(id);
            }
        }

        if (ids.Count == 0)
            throw new DomainException("Type the VLANs the trunk lets through, e.g. 10,20 or 10-30 - or \"all\".");

        return new AllowedVlans(false, ids);
    }

    // Purpose:       Writes the value back as text: "all", or the list with ranges, e.g. "10,20,30-40".
    // Precondition:  receives nothing.
    // Postcondition: returns the text (it can be read again with Parse).
    public override string ToString()
    {
        if (AllowsAll)
            return "all";

        // Join runs of following numbers into ranges: 30,31,32 -> "30-32"
        var parts = new List<string>();
        int? start = null, previous = null;
        foreach (var id in _ids)
        {
            if (start is null)
            {
                start = previous = id;
            }
            else if (id == previous + 1)
            {
                previous = id;
            }
            else
            {
                parts.Add(Range(start.Value, previous!.Value));
                start = previous = id;
            }
        }

        if (start is not null)
            parts.Add(Range(start.Value, previous!.Value));

        return string.Join(",", parts);
    }

    // Purpose:       Writes one run: "30" or "30-32".
    // Precondition:  receives first, last (first <= last).
    // Postcondition: returns the text.
    private static string Range(int first, int last) =>
        first == last
            ? first.ToString(CultureInfo.InvariantCulture)
            : $"{first.ToString(CultureInfo.InvariantCulture)}-{last.ToString(CultureInfo.InvariantCulture)}";

    // Purpose:       Reads one VLAN number of the list.
    // Precondition:  receives text - one part, e.g. "20".
    // Postcondition: returns the number. Throws DomainException when it is not a whole number from 1 to 4094.
    private static int ReadNumber(string text)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            throw new DomainException($"\"{text.Trim()}\" is not a VLAN number.");

        VlanIds.Check(id);
        return id;
    }
}
