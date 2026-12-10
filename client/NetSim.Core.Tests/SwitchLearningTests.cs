using NetSim.Core.Devices;       // NetworkDeviceFactory, DeviceType, NetworkDevice, Switch
using NetSim.Core.Networking;    // NetworkInterface, ConnectionType, MacAddress
using NetSim.Core.Persistence;   // NetworkSnapshotWriter, NetworkSnapshotReader
using NetSim.Core.Simulation;    // SimulationEngine, EthernetFrame, TestPayload, MacAddressTable
using NetSim.Core.Topology;      // Network

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 18: tests of the switch's MAC address table - it LEARNS where every sender is, sends a frame for a known address
// out of the right port ONLY, floods what it does not know, and FORGETS old lines and lines of ports that went down.
// Like SimulationEngineTests, the engine runs without its clock thread: the tests call Tick() themselves, so the
// simulation time moves exactly 400 ms per tick.
public class SwitchLearningTests
{
    // ----- Building small networks (the same helpers as in SimulationEngineTests) -----

    // Purpose:       Adds a device of the given kind to the network.
    // Precondition:  receives network; kind; name.
    // Postcondition: returns the new device, with its starting ports.
    private static NetworkDevice Add(Network network, DeviceType kind, string name)
    {
        var device = NetworkDeviceFactory.Create(kind, name);
        network.AddDevice(device);
        return device;
    }

    // Purpose:       Finds a device's first free Ethernet port (one that has a MAC address and no cable yet).
    // Precondition:  receives device.
    // Postcondition: returns the port (the test fails if there is none).
    private static NetworkInterface FreePort(NetworkDevice device) =>
        device.Interfaces.First(p => p.MacAddress is not null && !p.IsConnected);

    // Purpose:       Connects two devices with a cable of the right kind, so the link is up.
    // Precondition:  receives network; a, b - the devices; crossover - true for two devices of the same kind.
    // Postcondition: returns the two ports that were used (a's, b's).
    private static (NetworkInterface A, NetworkInterface B) Cable(Network network, NetworkDevice a, NetworkDevice b, bool crossover = false)
    {
        var portA = FreePort(a);
        var portB = FreePort(b);
        network.Connect(portA, portB, crossover ? ConnectionType.CopperCrossover : ConnectionType.CopperStraightThrough);
        return (portA, portB);
    }

    // Purpose:       Builds a frame from one port to another port's MAC address (to ONE device).
    // Precondition:  receives from - the sending port; to - the port whose address is the destination.
    // Postcondition: returns the frame.
    private static EthernetFrame To(NetworkInterface from, NetworkInterface to) =>
        new(from.MacAddress!.Value, to.MacAddress!.Value, new TestPayload(from.Device.Name));

    // Purpose:       Builds a frame from a port to everyone (broadcast).
    // Precondition:  receives from - the sending port.
    // Postcondition: returns the frame.
    private static EthernetFrame Broadcast(NetworkInterface from) =>
        new(from.MacAddress!.Value, MacAddress.Broadcast, new TestPayload(from.Device.Name));

    // The engine of a test, and the names of the devices that took / dropped frames - filled by its events
    private sealed class Recorder
    {
        public SimulationEngine Engine { get; } = new(action => action());   // "run it at once" - no UI thread in a test
        public List<string> Accepted { get; } = [];
        public List<(string Device, string? Reason)> Dropped { get; } = [];

        // Purpose:       Starts recording the engine's events.
        // Precondition:  receives nothing.
        // Postcondition: returns nothing (a constructor).
        public Recorder()
        {
            Engine.FrameAccepted += (_, e) => Accepted.Add(e.Device.Name);
            Engine.FrameDropped += (_, e) => Dropped.Add((e.Device.Name, e.Reason));
        }

        // Purpose:       Sends a frame and runs ticks until no frame is left on the cables.
        // Precondition:  receives from - the port to send from; frame - the frame.
        // Postcondition: returns nothing - everything the frame caused has happened.
        public void SendAndWait(NetworkInterface from, EthernetFrame frame)
        {
            Engine.Send(from, frame);
            for (int i = 0; i < 200 && Engine.FramesInTransit > 0; i++)
                Engine.Tick();
        }

        // Purpose:       Forgets what was recorded so far (to look only at what the NEXT frame does).
        // Precondition:  receives nothing.
        // Postcondition: returns nothing - both lists are empty.
        public void Reset()
        {
            Accepted.Clear();
            Dropped.Clear();
        }
    }

    // A switch with three PCs: PC1, PC2, PC3, each on its own switch port
    private sealed class Star
    {
        public Network Network { get; } = new("Test");
        public Switch Switch { get; }
        public NetworkInterface Pc1 { get; }   // PC1's own port
        public NetworkInterface Pc2 { get; }
        public NetworkInterface Pc3 { get; }
        public NetworkInterface SwitchToPc2 { get; }   // the switch's port that PC2 is plugged into

        // Purpose:       Builds the network.
        // Precondition:  receives nothing.
        // Postcondition: returns nothing (a constructor).
        public Star()
        {
            Switch = (Switch)Add(Network, DeviceType.Switch, "SW1");   // "(Switch)" = we know the factory made a Switch
            (Pc1, _) = Cable(Network, Add(Network, DeviceType.Pc, "PC1"), Switch);
            (Pc2, SwitchToPc2) = Cable(Network, Add(Network, DeviceType.Pc, "PC2"), Switch);
            (Pc3, _) = Cable(Network, Add(Network, DeviceType.Pc, "PC3"), Switch);
        }
    }

    // ----- Learning -----

    [Fact]
    // Purpose:       Test - a frame passing through the switch teaches it where its sender is.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_switch_learns_where_the_sender_is()
    {
        var net = new Star();
        var r = new Recorder();

        r.SendAndWait(net.Pc1, Broadcast(net.Pc1));

        // One line: PC1's address, behind the switch port PC1 is plugged into
        var entry = Assert.Single(net.Switch.MacTable.GetEntries(r.Engine.SimulationTime));
        Assert.Equal(net.Pc1.MacAddress, entry.MacAddress);
        Assert.Same(net.Pc1.Connection!.GetOtherEndpoint(net.Pc1), entry.Port);   // "Same" = the very same port object
    }

    [Fact]
    // Purpose:       Test - a frame for an address the switch does NOT know yet is flooded: the right PC takes it, the
    //                others drop it.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_frame_for_an_unknown_address_is_flooded()
    {
        var net = new Star();
        var r = new Recorder();

        r.SendAndWait(net.Pc1, To(net.Pc1, net.Pc2));   // the switch has never heard from PC2

        Assert.Equal(["PC2"], r.Accepted);
        Assert.Equal([("PC3", (string?)"not addressed to this device")], r.Dropped);   // PC3 got it too - and threw it away
    }

    [Fact]
    // Purpose:       Test - THE point of step 18: once the switch knows where PC2 is, a frame for PC2 goes out of PC2's
    //                port ONLY - PC3 never even sees it.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_frame_for_a_known_address_goes_out_of_its_port_only()
    {
        var net = new Star();
        var r = new Recorder();
        r.SendAndWait(net.Pc2, Broadcast(net.Pc2));   // PC2 speaks once - the switch learns where it is
        r.Reset();

        r.SendAndWait(net.Pc1, To(net.Pc1, net.Pc2));

        Assert.Equal(["PC2"], r.Accepted);
        Assert.Empty(r.Dropped);   // nobody else got it - so nobody had to drop it
    }

    [Fact]
    // Purpose:       Test - a broadcast is flooded even when the switch knows every address (it IS for everyone).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_broadcast_is_always_flooded()
    {
        var net = new Star();
        var r = new Recorder();
        r.SendAndWait(net.Pc2, Broadcast(net.Pc2));   // the switch learns PC2...
        r.SendAndWait(net.Pc3, Broadcast(net.Pc3));   // ...and PC3
        r.Reset();

        r.SendAndWait(net.Pc1, Broadcast(net.Pc1));

        Assert.Equal(["PC2", "PC3"], r.Accepted.Order().ToArray());
    }

    [Fact]
    // Purpose:       Test - two PCs behind ONE port of SW1 (through a second switch). When SW1 gets a frame for an address
    //                that is behind the very port it came in on, it drops it - the frame is already on that side.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_frame_for_the_side_it_came_from_is_dropped()
    {
        var network = new Network("Test");
        var sw1 = (Switch)Add(network, DeviceType.Switch, "SW1");
        var sw2 = (Switch)Add(network, DeviceType.Switch, "SW2");
        Cable(network, sw2, sw1, crossover: true);                           // switch - switch: a crossover cable
        var (pc1, _) = Cable(network, Add(network, DeviceType.Pc, "PC1"), sw2);
        var (pc2, _) = Cable(network, Add(network, DeviceType.Pc, "PC2"), sw2);
        var r = new Recorder();

        r.SendAndWait(pc2, Broadcast(pc2));   // both switches learn PC2: SW1 learns it behind its port to SW2
        sw2.MacTable.Clear();                 // SW2 forgets it, so it will flood the next frame - up to SW1 too
        r.Reset();

        r.SendAndWait(pc1, To(pc1, pc2));

        Assert.Equal(["PC2"], r.Accepted);                                                 // SW2's flood reached PC2
        Assert.Contains(r.Dropped, d => d.Device == "SW1" && d.Reason!.Contains("came in on"));   // SW1 did not send it back
    }

    [Fact]
    // Purpose:       Test - a PC that was plugged into ANOTHER switch port is found there after it speaks again.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_device_that_moved_is_learned_at_its_new_port()
    {
        var net = new Star();
        var r = new Recorder();
        r.SendAndWait(net.Pc2, Broadcast(net.Pc2));   // learned behind SwitchToPc2

        // Move PC2's cable to another free port of the switch
        net.Network.RemoveConnection(net.Pc2.Connection!);
        var newPort = net.Switch.Interfaces.First(p => p.MacAddress is not null && !p.IsConnected && !ReferenceEquals(p, net.SwitchToPc2));
        net.Network.Connect(net.Pc2, newPort, ConnectionType.CopperStraightThrough);

        r.SendAndWait(net.Pc2, Broadcast(net.Pc2));   // PC2 speaks again - from its new place

        var entry = Assert.Single(net.Switch.MacTable.GetEntries(r.Engine.SimulationTime), e => e.MacAddress == net.Pc2.MacAddress);
        Assert.Same(newPort, entry.Port);
    }

    // ----- Forgetting -----

    [Fact]
    // Purpose:       Test - a line that is not refreshed for the aging time is forgotten. Time is the SIMULATION time:
    //                it moves only when the clock ticks (400 ms a tick).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void An_old_line_is_forgotten_after_the_aging_time()
    {
        var net = new Star();
        net.Switch.SetMacAgingTime(1);   // remember for 1 second only
        var r = new Recorder();
        r.SendAndWait(net.Pc1, Broadcast(net.Pc1));
        Assert.Single(net.Switch.MacTable.GetEntries(r.Engine.SimulationTime));   // learned

        r.Engine.Tick();   // +0.4 s - still young enough
        Assert.Single(net.Switch.MacTable.GetEntries(r.Engine.SimulationTime));

        r.Engine.Tick();   // +0.8 s
        r.Engine.Tick();   // +1.2 s - older than 1 second now
        Assert.Empty(net.Switch.MacTable.GetEntries(r.Engine.SimulationTime));
    }

    [Fact]
    // Purpose:       Test - when the port an address was learned on is turned off, that line is forgotten: a frame for it
    //                is flooded again instead of being sent into a dead port.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_line_of_a_port_that_went_down_is_forgotten()
    {
        var net = new Star();
        var r = new Recorder();
        r.SendAndWait(net.Pc2, Broadcast(net.Pc2));   // learned behind SwitchToPc2

        net.Network.SetInterfaceEnabled(net.SwitchToPc2, false);   // that switch port is turned off

        Assert.DoesNotContain(net.Switch.MacTable.GetEntries(r.Engine.SimulationTime), e => e.MacAddress == net.Pc2.MacAddress);
    }

    [Fact]
    // Purpose:       Test - a full table learns no new address (it floods it instead); an address it already has is
    //                still refreshed.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_full_table_learns_no_new_address()
    {
        var net = new Star();
        var table = new MacAddressTable(capacity: 2, agingTime: TimeSpan.FromMinutes(5));
        var port = net.SwitchToPc2;   // any port that is on and has a cable

        Assert.True(table.Learn(MacAddress.Parse("00:00:00:00:00:01"), port, TimeSpan.Zero));
        Assert.True(table.Learn(MacAddress.Parse("00:00:00:00:00:02"), port, TimeSpan.Zero));
        Assert.False(table.Learn(MacAddress.Parse("00:00:00:00:00:03"), port, TimeSpan.Zero));   // no room
        Assert.True(table.Learn(MacAddress.Parse("00:00:00:00:00:01"), port, TimeSpan.FromSeconds(1)));   // known - refreshed

        Assert.Equal(2, table.Count);
        Assert.Null(table.Lookup(MacAddress.Parse("00:00:00:00:00:03"), TimeSpan.FromSeconds(1)));   // unknown -> flooded
    }

    // ----- Saving -----

    [Fact]
    // Purpose:       Test - the learned table is NOT saved (like a real switch, it learns again after a restart), but the
    //                aging time IS (it is a setting).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Saving_keeps_the_aging_time_but_not_the_learned_lines()
    {
        var net = new Star();
        net.Switch.SetMacAgingTime(42);
        var r = new Recorder();
        r.SendAndWait(net.Pc1, Broadcast(net.Pc1));   // the switch has a line now

        var snapshot = NetworkSnapshotWriter.ToSnapshot(net.Network, new Dictionary<NetSim.Core.Common.EntityId, (double, double)>());
        var loaded = (Switch)NetworkSnapshotReader.FromSnapshot(snapshot).Devices.Single(d => d.Name == "SW1");

        Assert.Equal(42, loaded.MacAgingTimeSeconds);
        Assert.Equal(0, loaded.MacTable.Count);
    }
}
