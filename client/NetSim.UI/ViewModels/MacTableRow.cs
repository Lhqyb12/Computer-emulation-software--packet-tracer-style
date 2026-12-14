namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 18: ONE line of a switch's MAC address table, as the Device Properties panel shows it - only text, ready to show.
// "sealed record" = a small class that only holds values, and two rows with the same values are EQUAL - the panel uses
// that to skip rebuilding the list when nothing changed
public sealed record MacTableRow(
    string VlanText,         // step 22: the VLAN the address was heard in, e.g. "10"
    string MacAddressText,   // e.g. "00:1A:2B:3C:4D:5E"
    string PortText,         // the switch's port it sits behind, e.g. "Fa0/1"
    string AgeText);         // how long ago the switch last heard from it, in simulation seconds, e.g. "12s"
