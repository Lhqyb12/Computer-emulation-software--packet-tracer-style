using NetSim.Core.Common;              // EntityId
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // DeviceType, NetworkDevice, Router, Switch, IIpDevice
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address
using NetSim.Core.Persistence;         // NetworkSnapshotWriter, NetworkSnapshotReader
using NetSim.Core.Routing;             // RouteKind
using NetSim.Core.Simulation;          // SimulationEngine, PingSession, EthernetFrame
using NetSim.Core.Switching;           // SwitchPortVlanSettings, AllowedVlans
using NetSim.Core.Topology;            // Network
using static NetSim.Core.Tests.TestNetwork;   // Add, Cable, SetIp - the shared helpers

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 22.2: tests of "router on a stick" - a router's subinterfaces (one per VLAN on one physical port, plugged into a
// switch trunk) route between VLANs: frames leave tagged with the subinterface's VLAN, a tagged frame reaches the
// subinterface of its VLAN, a subinterface follows its physical port, it can't take a cable, and it is saved.
// Like the other test files, the engine runs without its clock thread: the tests call Tick() themselves.
public class SubinterfaceTests
{
    // One switch, two VLANs, and a router on ONE trunk cable:
    //
    //   PC1 192.168.10.11 (VLAN 10) ─┐
    //                                 ├─ SW1 ══(trunk)══ R1 G0/0 ─┬─ G0/0.10 192.168.10.1
    //   PC3 192.168.20.13 (VLAN 20) ─┘                            └─ G0/0.20 192.168.20.1
    private sealed class Stick
    {
        public Network Network { get; } = new("Test");
        public SimulationEngine Engine { get; } = new(action => action());   // "run it at once" - no UI thread in a test
        public Switch Sw { get; }
        public Router R1 { get; }
        public NetworkDevice Pc1 { get; }
        public NetworkDevice Pc3 { get; }
        public NetworkInterface RouterPort { get; }   // R1's physical G0/0
        public NetworkInterface Sub10 { get; }
        public NetworkInterface Sub20 { get; }

        // Every drop with its reason, and every frame put on a cable (with the port it left from)
        public List<(string Device, string? Reason)> Dropped { get; } = [];
        public List<(NetworkInterface Port, EthernetFrame Frame)> Sent { get; } = [];

        // Purpose:       Builds the network and starts recording.
        // Precondition:  receives nothing.
        // Postcondition: returns nothing (a constructor).
        public Stick()
        {
            Sw = (Switch)Add(Network, DeviceType.Switch, "SW1");
            R1 = (Router)Add(Network, DeviceType.Router, "R1");
            Pc1 = Add(Network, DeviceType.Pc, "PC1");
            Pc3 = Add(Network, DeviceType.Pc, "PC3");

            Pc(Pc1, 10, "192.168.10.11/24", "192.168.10.1");
            Pc(Pc3, 20, "192.168.20.13/24", "192.168.20.1");

            // The router on ONE cable, into a trunk port of the switch
            var (routerPort, switchPort) = Cable(Network, R1, Sw);
            Sw.SetPortVlan(switchPort, SwitchPortVlanSettings.Trunk(AllowedVlans.All));
            RouterPort = routerPort;

            // One subinterface per VLAN, each the gateway of its VLAN
            Sub10 = R1.AddSubinterface(routerPort, 10);
            Sub20 = R1.AddSubinterface(routerPort, 20);
            SetIp(Sub10, "192.168.10.1/24");
            SetIp(Sub20, "192.168.20.1/24");

            Engine.FrameDropped += (_, e) => Dropped.Add((e.Device.Name, e.Reason));
            Engine.FrameSent += (_, e) => Sent.Add((e.Port, e.Frame));
        }

        // Purpose:       Plugs a PC into the switch, in a VLAN, and gives it an address and a gateway.
        // Precondition:  receives pc; vlan; cidr; gateway.
        // Postcondition: returns nothing.
        public void Pc(NetworkDevice pc, int vlan, string cidr, string gateway)
        {
            var (pcPort, swPort) = Cable(Network, pc, Sw);
            Sw.SetPortVlan(swPort, SwitchPortVlanSettings.Access(vlan));
            SetIp(pcPort, cidr, gateway);
        }

        // Purpose:       A device pings an address, and the clock ticks until the ping ends.
        // Precondition:  receives device; target; count.
        // Postcondition: returns the finished ping.
        public PingSession Ping(NetworkDevice device, string target, int count = 2)
        {
            var session = new PingSession(device, ((IIpDevice)device).Ip, IPv4Address.Parse(target), identifier: 1, count);
            Engine.Ticked += (_, now) => session.OnTick(now);
            session.Start(Engine, Engine.SimulationTime);

            for (int i = 0; i < 2000 && !session.IsFinished; i++)
                Engine.Tick();

            return session;
        }
    }

    // ----- Routing between VLANs on one cable -----

    [Fact]
    // Purpose:       Test - two VLANs talk through the router's subinterfaces on ONE cable; the answer passed one router.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_router_on_a_stick_routes_between_VLANs()
    {
        var net = new Stick();

        var ping = net.Ping(net.Pc1, "192.168.20.13");

        Assert.Equal(2, ping.Received);
        Assert.Contains(ping.Lines, l => l.EndsWith("TTL=127"));
    }

    [Fact]
    // Purpose:       Test - every frame the router puts on its trunk cable carries the VLAN of the subinterface it left
    //                from (10 or 20) - never untagged.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Frames_from_a_subinterface_leave_tagged()
    {
        var net = new Stick();

        net.Ping(net.Pc1, "192.168.20.13");

        var fromRouter = net.Sent.Where(s => s.Port == net.RouterPort).ToList();
        Assert.NotEmpty(fromRouter);
        Assert.All(fromRouter, s => Assert.Contains(s.Frame.VlanTag, new int?[] { 10, 20 }));
    }

    [Fact]
    // Purpose:       Test - a PC can ping its gateway, the subinterface of its VLAN.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_PC_pings_its_subinterface_gateway()
    {
        var net = new Stick();

        var ping = net.Ping(net.Pc1, "192.168.10.1");

        Assert.Equal(2, ping.Received);
        Assert.Contains(ping.Lines, l => l.EndsWith("TTL=255"));   // the router itself answered
    }

    [Fact]
    // Purpose:       Test - each subinterface gives the routing table its own connected line.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Each_subinterface_has_a_connected_line()
    {
        var net = new Stick();

        var lines = net.R1.Routing.GetEntries(net.R1.Interfaces).Select(e => e.ToString()).ToList();

        Assert.Contains("C  192.168.10.0/24 is directly connected, G0/0.10", lines);
        Assert.Contains("C  192.168.20.0/24 is directly connected, G0/0.20", lines);
    }

    [Fact]
    // Purpose:       Test - a tagged frame of a VLAN that has no subinterface on the port is dropped, with the reason.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_VLAN_without_a_subinterface_is_dropped()
    {
        var net = new Stick();
        var pc9 = Add(net.Network, DeviceType.Pc, "PC9");
        net.Pc(pc9, 30, "192.168.30.19/24", "192.168.30.1");   // VLAN 30 - the router has no G0/0.30

        net.Ping(pc9, "192.168.30.1", count: 1);

        Assert.Contains(net.Dropped, d => d.Device == "R1" && d.Reason == "VLAN 30 has no subinterface on G0/0");
    }

    // ----- A subinterface and its physical port -----

    [Fact]
    // Purpose:       Test - a subinterface follows its physical port: unplugging the cable takes both lines away, and
    //                turning the port off turns the subinterfaces off too.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_subinterface_follows_its_physical_port()
    {
        var net = new Stick();

        net.Network.SetInterfaceEnabled(net.RouterPort, false);
        Assert.False(net.Sub10.IsEnabled);

        net.Network.SetInterfaceEnabled(net.RouterPort, true);
        net.Network.RemoveConnection(net.RouterPort.Connection!);
        Assert.False(net.Sub10.IsConnected);
        Assert.DoesNotContain(net.R1.Routing.GetEntries(net.R1.Interfaces), e => e.Kind == RouteKind.Connected);
    }

    [Fact]
    // Purpose:       Test - a subinterface shares its port's MAC address, and a cable can't be plugged into it.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_subinterface_shares_the_MAC_and_takes_no_cable()
    {
        var net = new Stick();
        var other = Add(net.Network, DeviceType.Pc, "PC7");

        Assert.Equal(net.RouterPort.MacAddress, net.Sub10.MacAddress);
        Assert.False(net.Sub10.IsAvailable);   // the cable tool never offers it
        Assert.Throws<DomainException>(() =>
            net.Network.Connect(net.Sub10, other.Interfaces.First(p => p.MacAddress is not null), ConnectionType.CopperCrossover));
    }

    [Fact]
    // Purpose:       Test - bad subinterfaces are refused: the same one twice, a bad VLAN, a Serial port, a subinterface
    //                of a subinterface.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Bad_subinterfaces_are_refused()
    {
        var net = new Stick();
        var serial = net.R1.Interfaces.First(p => p.InterfaceType == InterfaceType.Serial);

        Assert.Throws<DomainException>(() => net.R1.AddSubinterface(net.RouterPort, 10));     // already there
        Assert.Throws<DomainException>(() => net.R1.AddSubinterface(net.RouterPort, 5000));   // not a VLAN
        Assert.Throws<DomainException>(() => net.R1.AddSubinterface(serial, 10));             // not Ethernet
        Assert.Throws<DomainException>(() => net.R1.AddSubinterface(net.Sub10, 30));          // on a subinterface
    }

    [Fact]
    // Purpose:       Test - removing a subinterface removes the port and its routing line.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Removing_a_subinterface_removes_its_line()
    {
        var net = new Stick();

        Assert.True(net.R1.RemoveSubinterface(net.Sub20));

        Assert.DoesNotContain(net.R1.Interfaces, p => p.Name == "GigabitEthernet0/0.20");
        Assert.DoesNotContain(net.R1.Routing.GetEntries(net.R1.Interfaces), e => e.Network == IPv4Address.Parse("192.168.20.0"));
        Assert.Throws<DomainException>(() => net.R1.RemoveSubinterface(net.RouterPort));   // a physical port can't be removed
    }

    [Fact]
    // Purpose:       Test - the subinterfaces are saved with the project (with their addresses) and are subinterfaces again
    //                after loading.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Subinterfaces_are_saved_and_loaded()
    {
        var net = new Stick();

        var snapshot = NetworkSnapshotWriter.ToSnapshot(net.Network, new Dictionary<EntityId, (double X, double Y)>());
        var loaded = (Router)NetworkSnapshotReader.FromSnapshot(snapshot).GetDevice(net.R1.Id)!;
        var sub10 = loaded.Interfaces.Single(p => p.Name == "GigabitEthernet0/0.10");

        Assert.True(sub10.IsSubinterface);
        Assert.Equal(10, sub10.SubinterfaceVlan);
        Assert.Equal("GigabitEthernet0/0", sub10.Parent!.Name);
        Assert.Equal(IPv4Address.Parse("192.168.10.1"), sub10.IPv4Configuration!.Address);
        Assert.Equal(2, loaded.Subinterfaces.Count());
    }
}
