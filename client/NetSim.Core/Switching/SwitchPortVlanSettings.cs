using System.Globalization;            // CultureInfo
using NetSim.Core.Common.Exceptions;   // DomainException

namespace NetSim.Core.Switching;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 22: the VLAN settings of ONE switch port: Access in one VLAN, or Trunk with the VLANs it lets through.
// "sealed record" = a small class that only holds values. Private constructor - use Access / Trunk, which check them
public sealed record SwitchPortVlanSettings
{
    // Purpose:       Builds the settings from values that were already checked.
    // Precondition:  receives mode, accessVlan, allowed.
    // Postcondition: returns nothing (a constructor).
    private SwitchPortVlanSettings(SwitchPortMode mode, int accessVlan, AllowedVlans allowed)
    {
        Mode = mode;
        AccessVlan = accessVlan;
        Allowed = allowed;
    }

    // What every switch port starts with: Access in VLAN 1 - so a network from before step 22 works as before
    public static readonly SwitchPortVlanSettings Default = new(SwitchPortMode.Access, VlanIds.Default, AllowedVlans.All);

    // Access or Trunk
    public SwitchPortMode Mode { get; }

    // The port's VLAN while it is an Access port (kept while it is a trunk, so switching back remembers it)
    public int AccessVlan { get; }

    // The VLANs a trunk lets through (kept while it is an Access port)
    public AllowedVlans Allowed { get; }

    // Purpose:       Builds Access settings.
    // Precondition:  receives vlan - the port's VLAN.
    // Postcondition: returns the settings. Throws DomainException when vlan is not from 1 to 4094.
    public static SwitchPortVlanSettings Access(int vlan)
    {
        VlanIds.Check(vlan);
        return new SwitchPortVlanSettings(SwitchPortMode.Access, vlan, AllowedVlans.All);
    }

    // Purpose:       Builds Trunk settings.
    // Precondition:  receives allowed - the VLANs it lets through; accessVlan - the Access VLAN to remember (default 1).
    // Postcondition: returns the settings.
    public static SwitchPortVlanSettings Trunk(AllowedVlans allowed, int accessVlan = VlanIds.Default)
    {
        ArgumentNullException.ThrowIfNull(allowed);   // null is not allowed
        VlanIds.Check(accessVlan);
        return new SwitchPortVlanSettings(SwitchPortMode.Trunk, accessVlan, allowed);
    }

    // Purpose:       Does a frame of this VLAN go in / out of this port?
    // Precondition:  receives vlan.
    // Postcondition: returns true for an Access port of exactly this VLAN, or a trunk that lets it through.
    public bool Carries(int vlan) => Mode == SwitchPortMode.Access ? vlan == AccessVlan : Allowed.Contains(vlan);

    // Purpose:       Says the settings in a few words, for the port's card.
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "Access · VLAN 10" or "Trunk · VLANs 10,20" / "Trunk · all VLANs".
    public string Describe() => Mode == SwitchPortMode.Access
        ? $"Access · VLAN {AccessVlan}"
        : Allowed.AllowsAll ? "Trunk · all VLANs" : $"Trunk · VLANs {Allowed}";

    // Purpose:       Writes the settings as a short text for the saved settings.
    // Precondition:  receives nothing.
    // Postcondition: returns "a:10" (Access, VLAN 10) or "t:10,20" / "t:all" (Trunk).
    public string ToSettingsText() => Mode == SwitchPortMode.Access
        ? "a:" + AccessVlan.ToString(CultureInfo.InvariantCulture)
        : "t:" + Allowed;

    // Purpose:       Reads settings back from their saved text (ToSettingsText).
    // Precondition:  receives text.
    // Postcondition: returns true and the settings in "settings" when the text is valid; false (and null) otherwise -
    //                a damaged saved value is skipped, never a crash.
    public static bool TryParseSettingsText(string? text, out SwitchPortVlanSettings? settings)
    {
        settings = null;
        if (text is null || text.Length < 3 || text[1] != ':')
            return false;

        var value = text[2..];   // the part after "a:" / "t:"
        try
        {
            if (text[0] == 'a' && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var vlan))
                settings = Access(vlan);
            else if (text[0] == 't')
                settings = Trunk(AllowedVlans.Parse(value));
        }
        catch (DomainException)
        {
            settings = null;   // the values are not valid
        }

        return settings is not null;
    }
}
