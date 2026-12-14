using NetSim.Core.Common;              // EntityId
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // DeviceType, NetworkDevice, Switch, IIpDevice
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address
using NetSim.Core.Persistence;         // NetworkSnapshotWriter, NetworkSnapshotReader
using NetSim.Core.Simulation;          // SimulationEngine, PingSession
using NetSim.Core.Switching;           // SwitchPortVlanSettings, AllowedVlans, SwitchPortMode
using NetSim.Core.Topology;            // Network
using static NetSim.Core.Tests.TestNetwork;   // Add, Cable, SetIp, Broadcast - the shared helpers

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 22: tests of VLANs - a switch's ports split into VLANs (a frame never leaves its VLAN, even a broadcast), a trunk
// carries several VLANs between switches with a tag (VLAN 1 without one), the allowed list of a trunk, tagged frames
// where they do not belong, the MAC table per VLAN, routing between VLANs, and saving the settings.
// Like the other test files, the engine runs without its clock thread: the tests call Tick() themselves.
public class VlanTests
{
    // A small network: switches, PCs and maybe a router, with recording of what happened
    private sealed class Lab
    {
        public Network Network { get; } = new("Test");
        public SimulationEngine Engine { get; } = new(action => action());   // "run it at once" - no UI thread in a test

        // Who took a frame; every drop with its reason; every frame put on a cable (with the port it left from)
        public List<string> Accepted { get; } = [];
        public List<(string Device, string? Reason)> Dropped { get; } = [];
        public List<(NetworkInterface Port, EthernetFrame Frame)> Sent { get; } = [];

        // Purpose:       Builds an empty lab and starts recording.
        // Precondition:  receives nothing.
        // Postcondition: returns nothing (a constructor).
        public Lab()
        {
            Engine.FrameAccepted += (_, e) => Accepted.Add(e.Device.Name);
            Engine.FrameDropped += (_, e) => Dropped.Add((e.Device.Name, e.Reason));
            Engine.FrameSent += (_, e) => Sent.Add((e.Port, e.Frame));
        }

        // Purpose:       Adds a PC, plugs it into a switch port of a VLAN, and gives it an address.
        // Precondition:  receives sw; name; vlan - the switch port's VLAN; cidr; gateway (or null).
        // Postcondition: returns the PC (its switch port is Access in that VLAN).
        public NetworkDevice Pc(Switch sw, string name, int vlan, string cidr, string? gateway = null)
        {
            var pc = Add(Network, DeviceType.Pc, name);
            var (pcPort, swPort) = Cable(Network, pc, sw);
            sw.SetPortVlan(swPort, SwitchPortVlanSettings.Access(vlan));
            SetIp(pcPort, cidr, gateway);
            return pc;
        }

        // Purpose:       Connects two switches with a crossover cable and makes both ends trunks.
        // Precondition:  receives a, b; allowed - the trunks' allowed VLANs ("all" by default).
        // Postcondition: returns the two trunk ports (a's, b's).
        public (NetworkInterface A, NetworkInterface B) Trunk(Switch a, Switch b, string allowed = "all")
        {
            var (portA, portB) = Cable(Network, a, b, crossover: true);
            a.SetPortVlan(portA, SwitchPortVlanSettings.Trunk(AllowedVlans.Parse(allowed)));
            b.SetPortVlan(portB, SwitchPortVlanSettings.Trunk(AllowedVlans.Parse(allowed)));
            return (portA, portB);
        }

        // Purpose:       Sends a broadcast test message from a device's first port and lets the ticks run.
        // Precondition:  receives device.
        // Postcondition: returns nothing - everything it caused has happened.
        public void BroadcastFrom(NetworkDevice device)
        {
            Engine.Send(device.Interfaces.First(p => p.IsConnected), Broadcast(device.Interfaces.First(p => p.IsConnected)));
            RunTicks();
        }

        // Purpose:       A device pings an address, and the clock ticks until the ping ends.
        // Precondition:  receives device; target; count.
        // Postcondition: returns the finished ping.
        public PingSession Ping(NetworkDevice device, string target, int count = 1)
        {
            var session = new PingSession(device, ((IIpDevice)device).Ip, IPv4Address.Parse(target), identifier: 1, count);
            Engine.Ticked += (_, now) => session.OnTick(now);
            session.Start(Engine, Engine.SimulationTime);

            for (int i = 0; i < 2000 && !session.IsFinished; i++)
                Engine.Tick();

            return session;
        }

        // Purpose:       Ticks until nothing is on the cables (at most 200 ticks).
        // Precondition:  receives nothing.
        // Postcondition: returns nothing.
        public void RunTicks()
        {
            for (int i = 0; i < 200 && Engine.FramesInTransit > 0; i++)
                Engine.Tick();
        }
    }

    // ----- One switch -----

    [Fact]
    // Purpose:       Test - a broadcast stays inside its VLAN: only the PC of the same VLAN gets it; the others hear
    //                nothing at all.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_broadcast_stays_inside_its_VLAN()
    {
        var lab = new Lab();
        var sw = (Switch)Add(lab.Network, DeviceType.Switch, "SW1");
        var pc1 = lab.Pc(sw, "PC1", 10, "192.168.10.11/24");
        lab.Pc(sw, "PC2", 10, "192.168.10.12/24");
        lab.Pc(sw, "PC3", 20, "192.168.20.13/24");
        lab.Pc(sw, "PC4", 20, "192.168.20.14/24");

        lab.BroadcastFrom(pc1);

        Assert.Equal(["PC2"], lab.Accepted);
        Assert.DoesNotContain(lab.Dropped, d => d.Device is "PC3" or "PC4");   // they did not even hear it
    }

    [Fact]
    // Purpose:       Test - two PCs in DIFFERENT VLANs can't talk, even with addresses of the same network.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Different_VLANs_do_not_talk_even_in_the_same_IP_network()
    {
        var lab = new Lab();
        var sw = (Switch)Add(lab.Network, DeviceType.Switch, "SW1");
        var pc1 = lab.Pc(sw, "PC1", 10, "192.168.10.11/24");
        lab.Pc(sw, "PC2", 10, "192.168.10.12/24");
        lab.Pc(sw, "PC3", 20, "192.168.10.13/24");   // the same IP network - but VLAN 20

        var sameVlan = lab.Ping(pc1, "192.168.10.12");
        var otherVlan = lab.Ping(pc1, "192.168.10.13");

        Assert.Equal(1, sameVlan.Received);
        Assert.Equal(0, otherVlan.Received);
    }

    [Fact]
    // Purpose:       Test - the MAC table learns every address in its VLAN.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_MAC_table_learns_per_VLAN()
    {
        var lab = new Lab();
        var sw = (Switch)Add(lab.Network, DeviceType.Switch, "SW1");
        var pc1 = lab.Pc(sw, "PC1", 10, "192.168.10.11/24");
        lab.Pc(sw, "PC2", 10, "192.168.10.12/24");

        lab.BroadcastFrom(pc1);

        var entry = Assert.Single(sw.MacTable.GetEntries(lab.Engine.SimulationTime));
        Assert.Equal(10, entry.Vlan);
        Assert.Null(sw.MacTable.Lookup(entry.MacAddress, lab.Engine.SimulationTime, vlan: 20));   // not in another VLAN
    }

    [Fact]
    // Purpose:       Test - moving a port to another VLAN makes the switch forget what it learned behind that port.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Moving_a_port_to_another_VLAN_forgets_its_addresses()
    {
        var lab = new Lab();
        var sw = (Switch)Add(lab.Network, DeviceType.Switch, "SW1");
        var pc1 = lab.Pc(sw, "PC1", 10, "192.168.10.11/24");
        lab.Pc(sw, "PC2", 10, "192.168.10.12/24");
        lab.BroadcastFrom(pc1);

        var swPort = pc1.Interfaces.First(p => p.IsConnected).Connection!.GetOtherEndpoint(pc1.Interfaces.First(p => p.IsConnected));
        sw.SetPortVlan(swPort, SwitchPortVlanSettings.Access(30));

        Assert.Empty(sw.MacTable.GetEntries(lab.Engine.SimulationTime));
    }

    // ----- Trunks -----

    [Fact]
    // Purpose:       Test - a trunk carries each VLAN to the other switch WITH its tag, and the other switch delivers it
    //                only to its ports of that VLAN.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_trunk_carries_each_VLAN_with_its_tag()
    {
        var lab = new Lab();
        var sw1 = (Switch)Add(lab.Network, DeviceType.Switch, "SW1");
        var sw2 = (Switch)Add(lab.Network, DeviceType.Switch, "SW2");
        var pc1 = lab.Pc(sw1, "PC1", 10, "192.168.10.11/24");
        lab.Pc(sw1, "PC3", 20, "192.168.20.13/24");
        lab.Pc(sw2, "PC2", 10, "192.168.10.12/24");
        lab.Pc(sw2, "PC4", 20, "192.168.20.14/24");
        var (trunk1, _) = lab.Trunk(sw1, sw2);

        var ping = lab.Ping(pc1, "192.168.10.12");

        Assert.Equal(1, ping.Received);
        var onTrunk = lab.Sent.Where(s => s.Port == trunk1).ToList();
        Assert.NotEmpty(onTrunk);
        Assert.All(onTrunk, s => Assert.Equal(10, s.Frame.VlanTag));            // every frame on the trunk: tag 10
        Assert.DoesNotContain(lab.Accepted, name => name is "PC3" or "PC4");   // VLAN 20 heard nothing
    }

    [Fact]
    // Purpose:       Test - VLAN 1 (the native VLAN) crosses a trunk WITHOUT a tag.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void VLAN_1_crosses_a_trunk_without_a_tag()
    {
        var lab = new Lab();
        var sw1 = (Switch)Add(lab.Network, DeviceType.Switch, "SW1");
        var sw2 = (Switch)Add(lab.Network, DeviceType.Switch, "SW2");
        var pc1 = lab.Pc(sw1, "PC1", 1, "192.168.1.11/24");
        lab.Pc(sw2, "PC2", 1, "192.168.1.12/24");
        var (trunk1, _) = lab.Trunk(sw1, sw2);

        lab.BroadcastFrom(pc1);

        Assert.Contains("PC2", lab.Accepted);
        Assert.All(lab.Sent.Where(s => s.Port == trunk1), s => Assert.Null(s.Frame.VlanTag));
    }

    [Fact]
    // Purpose:       Test - a VLAN that is not in the trunk's allowed list does not cross it.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_VLAN_not_allowed_on_the_trunk_does_not_cross_it()
    {
        var lab = new Lab();
        var sw1 = (Switch)Add(lab.Network, DeviceType.Switch, "SW1");
        var sw2 = (Switch)Add(lab.Network, DeviceType.Switch, "SW2");
        var pc1 = lab.Pc(sw1, "PC1", 10, "192.168.10.11/24");
        var pc3 = lab.Pc(sw1, "PC3", 20, "192.168.20.13/24");
        lab.Pc(sw2, "PC2", 10, "192.168.10.12/24");
        lab.Pc(sw2, "PC4", 20, "192.168.20.14/24");
        lab.Trunk(sw1, sw2, allowed: "10");   // only VLAN 10

        lab.BroadcastFrom(pc1);
        lab.BroadcastFrom(pc3);

        Assert.Contains("PC2", lab.Accepted);         // VLAN 10 crossed
        Assert.DoesNotContain("PC4", lab.Accepted);   // VLAN 20 did not
        Assert.Contains(lab.Dropped, d => d.Device == "SW1" && d.Reason == "the switch has no other connected port in VLAN 20");
    }

    [Fact]
    // Purpose:       Test - a trunk plugged into an ACCESS port of the other switch: its tagged frames are dropped there.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_tagged_frame_on_an_access_port_is_dropped()
    {
        var lab = new Lab();
        var sw1 = (Switch)Add(lab.Network, DeviceType.Switch, "SW1");
        var sw2 = (Switch)Add(lab.Network, DeviceType.Switch, "SW2");
        var pc1 = lab.Pc(sw1, "PC1", 10, "192.168.10.11/24");
        var (portA, _) = Cable(lab.Network, sw1, sw2, crossover: true);
        sw1.SetPortVlan(portA, SwitchPortVlanSettings.Trunk(AllowedVlans.All));   // only SW1's side is a trunk

        lab.BroadcastFrom(pc1);

        Assert.Contains(lab.Dropped, d => d.Device == "SW2" && d.Reason!.Contains("tagged frame (VLAN 10) arrived on an access port"));
    }

    [Fact]
    // Purpose:       Test - a PC plugged into a trunk port drops the tagged frames it gets (only switches read tags).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_PC_on_a_trunk_port_drops_tagged_frames()
    {
        var lab = new Lab();
        var sw = (Switch)Add(lab.Network, DeviceType.Switch, "SW1");
        var pc1 = lab.Pc(sw, "PC1", 10, "192.168.10.11/24");
        var pc9 = lab.Pc(sw, "PC9", 1, "192.168.10.99/24");
        var pc9SwitchPort = pc9.Interfaces.First(p => p.IsConnected).Connection!.GetOtherEndpoint(pc9.Interfaces.First(p => p.IsConnected));
        sw.SetPortVlan(pc9SwitchPort, SwitchPortVlanSettings.Trunk(AllowedVlans.All));   // a mistake: a PC on a trunk

        lab.BroadcastFrom(pc1);

        Assert.Contains(lab.Dropped, d => d.Device == "PC9" && d.Reason!.Contains("does not understand VLAN tags"));
    }

    // ----- Routing between VLANs -----

    [Fact]
    // Purpose:       Test - two VLANs talk through a router with one port in each (like step 21): the answer comes back
    //                with TTL 127.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_router_with_a_port_in_each_VLAN_routes_between_them()
    {
        var lab = new Lab();
        var sw = (Switch)Add(lab.Network, DeviceType.Switch, "SW1");
        var router = Add(lab.Network, DeviceType.Router, "R1");
        var pc1 = lab.Pc(sw, "PC1", 10, "192.168.10.11/24", gateway: "192.168.10.1");
        lab.Pc(sw, "PC3", 20, "192.168.20.13/24", gateway: "192.168.20.1");

        var (r0, sw0) = Cable(lab.Network, router, sw);
        var (r1, sw1Port) = Cable(lab.Network, router, sw);
        sw.SetPortVlan(sw0, SwitchPortVlanSettings.Access(10));
        sw.SetPortVlan(sw1Port, SwitchPortVlanSettings.Access(20));
        SetIp(r0, "192.168.10.1/24");
        SetIp(r1, "192.168.20.1/24");

        var ping = lab.Ping(pc1, "192.168.20.13", count: 2);

        Assert.Equal(2, ping.Received);
        Assert.Contains(ping.Lines, l => l.EndsWith("TTL=127"));
    }

    // ----- Settings -----

    [Fact]
    // Purpose:       Test - every port starts as Access in VLAN 1 (so older networks work as before).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Every_port_starts_as_access_in_VLAN_1()
    {
        var sw = (Switch)NetworkDeviceFactory.Create(DeviceType.Switch, "SW1");

        Assert.All(sw.Interfaces, p =>
        {
            var settings = sw.GetPortVlan(p);
            Assert.Equal(SwitchPortMode.Access, settings.Mode);
            Assert.Equal(1, settings.AccessVlan);
        });
    }

    [Fact]
    // Purpose:       Test - the allowed list is read and written like Cisco's, and bad lists are refused.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Allowed_lists_are_read_and_written_with_ranges()
    {
        Assert.Equal("10,20,30-32", AllowedVlans.Parse("20, 10, 30-32").ToString());
        Assert.True(AllowedVlans.Parse("all").AllowsAll);
        Assert.True(AllowedVlans.Parse("").AllowsAll);
        Assert.Throws<DomainException>(() => AllowedVlans.Parse("5000"));
        Assert.Throws<DomainException>(() => AllowedVlans.Parse("40-30"));
        Assert.Throws<DomainException>(() => AllowedVlans.Parse("abc"));
        Assert.Throws<DomainException>(() => SwitchPortVlanSettings.Access(0));
    }

    [Fact]
    // Purpose:       Test - the ports' VLAN settings are saved with the project and read back.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Port_VLANs_are_saved_and_loaded()
    {
        var lab = new Lab();
        var sw = (Switch)Add(lab.Network, DeviceType.Switch, "SW1");
        var ports = sw.Interfaces.Where(p => p.MacAddress is not null).ToList();
        sw.SetPortVlan(ports[0], SwitchPortVlanSettings.Access(10));
        sw.SetPortVlan(ports[1], SwitchPortVlanSettings.Trunk(AllowedVlans.Parse("10,20")));

        var snapshot = NetworkSnapshotWriter.ToSnapshot(lab.Network, new Dictionary<EntityId, (double X, double Y)>());
        var loaded = (Switch)NetworkSnapshotReader.FromSnapshot(snapshot).GetDevice(sw.Id)!;
        var loadedPorts = loaded.Interfaces.Where(p => p.MacAddress is not null).ToList();

        Assert.Equal("Access · VLAN 10", loaded.GetPortVlan(loadedPorts[0]).Describe());
        Assert.Equal("Trunk · VLANs 10,20", loaded.GetPortVlan(loadedPorts[1]).Describe());
        Assert.Equal("Access · VLAN 1", loaded.GetPortVlan(loadedPorts[2]).Describe());
    }
}
