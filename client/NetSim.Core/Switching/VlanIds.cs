using NetSim.Core.Common.Exceptions;   // DomainException

namespace NetSim.Core.Switching;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 22: the rules of VLAN numbers, in one place.
// "static class" = only fixed values and static methods - nobody builds a VlanIds object
public static class VlanIds
{
    // The lowest and highest VLAN numbers a switch can use (the 802.1Q tag has 12 bits: 0 and 4095 are reserved)
    public const int Min = 1;
    public const int Max = 4094;

    // VLAN 1 - every switch port starts in it, so a network built before step 22 works exactly as before. It is also the
    // trunk's "native" VLAN: its frames cross a trunk WITHOUT a tag (like on Cisco), and an untagged frame that arrives on
    // a trunk belongs to it
    public const int Default = 1;

    // Purpose:       Is a number a valid VLAN?
    // Precondition:  receives id.
    // Postcondition: returns true when it is from 1 to 4094.
    public static bool IsValid(int id) => id is >= Min and <= Max;

    // Purpose:       Checks a VLAN number.
    // Precondition:  receives id.
    // Postcondition: returns nothing. Throws DomainException, with a clear reason, when it is not from 1 to 4094.
    public static void Check(int id)
    {
        if (!IsValid(id))
            throw new DomainException($"{id} is not a VLAN number - use a number from {Min} to {Max}.");
    }
}
