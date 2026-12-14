namespace NetSim.Core.Switching;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 22: what a switch port does with VLANs.
// "enum" = a fixed list of named choices
public enum SwitchPortMode
{
    Access,   // ONE VLAN - a PC is plugged in here; frames go in and out WITHOUT a tag (the PC never knows about VLANs)
    Trunk,    // MANY VLANs - another switch (or a router) is plugged in here; frames carry a tag that says their VLAN
}
