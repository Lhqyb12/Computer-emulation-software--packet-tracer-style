namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 19: ONE line of a device's ARP table, as the Device Properties panel shows it - only text, ready to show.
// "sealed record" = a small class that only holds values, and two rows with the same values are EQUAL - so the panel can
// skip rebuilding the list when nothing changed (like MacTableRow, step 18)
public sealed record ArpTableRow(
    string IpAddressText,    // e.g. "192.168.1.20"
    string MacAddressText,   // e.g. "00:AA:BB:CC:DD:EE"
    string DetailsText);     // the device's port it was learned on, and its age in simulation seconds, e.g. "Fa0 · 12s"
