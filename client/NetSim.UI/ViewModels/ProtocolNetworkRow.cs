using NetSim.Core.Routing;   // NetworkPrefix

namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 25.2: ONE network in the RIP section of a router's Device Properties window - a box the user ticks. Step 25.7:
// the OSPF section uses the same rows (so the name became ProtocolNetworkRow).
// "sealed record" = a small class that only holds values, and two rows with the same values are EQUAL - so the panel can
// skip rebuilding the list when nothing changed
public sealed record ProtocolNetworkRow(
    NetworkPrefix Prefix,   // the network itself (so the command knows which one)
    bool IsEnabled)         // is the protocol (RIP / OSPF) on for it?
{
    // The text next to the box, e.g. "10.0.0.0/24"
    public string Text => Prefix.ToString();
}
