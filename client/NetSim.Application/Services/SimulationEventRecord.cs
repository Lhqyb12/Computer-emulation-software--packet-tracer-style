using System;                    // TimeSpan
using NetSim.Core.Common;        // EntityId
using NetSim.Core.Devices;       // NetworkDevice
using NetSim.Core.Networking;    // NetworkInterface
using NetSim.Core.Simulation;    // PacketKind, EthernetFrame

namespace NetSim.Application.Services;   // the "address" of this file: the Services part of the Application layer

// Step 26: what happened to a frame - one line of the event table of the simulation mode.
// "enum" = a fixed list of named choices
public enum SimulationEventType
{
    Sent,       // a device put the frame on a cable - it arrives at the other end at the next step
    Received,   // the frame reached a device it was meant for, and the device took it
    Dropped,    // a device threw the frame away - Reason says why (not always a problem: "not for me" is normal)
}

// Step 26: one event of the simulation mode - when, where, what happened, and to what kind of message.
// "sealed record" = a small class that only holds values
public sealed record SimulationEventRecord(
    TimeSpan Time,              // the simulation time it happened at
    SimulationEventType Type,   // sent / received / dropped
    NetworkDevice Device,       // where it happened
    NetworkInterface Port,      // the port: out of it (sent), into it (received / dropped)
    EntityId? ConnectionId,     // sent: the cable the frame is on now (for the moving envelope); null for the others
    PacketKind Kind,            // ARP, ICMP, TCP... (the filter boxes and the envelope's color)
    EthernetFrame Frame,        // step 27: the frame itself - the packet inspector opens it layer by layer
    string Summary,             // what the message is, in one line, e.g. "TCP SYN seq=4100 (50000 -> 80)"
    string? Reason);            // dropped: why; null for the others
