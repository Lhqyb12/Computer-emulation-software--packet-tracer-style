using NetSim.Core.Common;   // Guard

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 17: the first real kind of frame content - a simple test message ("hello from PC1"). It lets us see the engine
// work before ARP and ping exist: a device sends it to everyone (broadcast), and we watch who receives it.
// ": FramePayload" = it IS a frame payload, and fills in the three abstract members its own way.
// "sealed" = no other class can be built on this one
public sealed class TestPayload : FramePayload
{
    // Purpose:       Builds a test message.
    // Precondition:  receives senderName - the name of the device that sends it (not empty).
    // Postcondition: returns nothing (a constructor). Throws DomainException when the name is empty.
    public TestPayload(string senderName)
    {
        SenderName = Guard.AgainstNullOrWhiteSpace(senderName, nameof(senderName));   // check it and keep it clean
    }

    // The name of the device that sent the message (kept, so the receiver can say who it came from)
    public string SenderName { get; }

    // Purpose:       The test message's own answers to FramePayload's abstract questions.
    // Precondition:  receives nothing.
    // Postcondition: returns the EtherType for test frames, the name "TEST", and "Test message from <sender>".
    // "override" = this kind's own answer to the abstract member
    public override EtherType EtherType => EtherType.Test;
    public override string Protocol => "TEST";
    public override string Describe() => $"Test message from {SenderName}";

    // Purpose:       Step 27 - the layer of the test message for the packet inspector.
    // Precondition:  receives nothing.
    // Postcondition: returns one layer with the sender's name.
    public override IReadOnlyList<PacketLayer> InspectLayers() =>
        [new PacketLayer(7, "Test message", [new("Sent by", SenderName)])];
}
