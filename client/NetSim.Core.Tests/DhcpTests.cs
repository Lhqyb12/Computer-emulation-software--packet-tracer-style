using NetSim.Core.Common;              // EntityId
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // DeviceType, NetworkDevice, EndDevice, Router, Switch, IIpDevice
using NetSim.Core.Dhcp;                // DhcpPool, DhcpMessage, DhcpMessageType, DhcpClientState
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, SubnetMask
using NetSim.Core.Persistence;         // NetworkSnapshotWriter, NetworkSnapshotReader
using NetSim.Core.Simulation;          // SimulationEngine, PingSession, EthernetFrame, Ipv4Packet, UdpDatagram
using NetSim.Core.Switching;           // SwitchPortVlanSettings, AllowedVlans
using NetSim.Core.Topology;            // Network
using static NetSim.Core.Tests.TestNetwork;   // Add, Cable, SetIp - the shared helpers

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 23: tests of DHCP - a PC set to DHCP gets its address, mask and gateway from the router's pool in four messages
// (Discover, Offer, Request, Ack), excluded addresses are never handed out, two PCs never get the same address, the
// lease is extended at half its time and given back when it ends, no server = no address (and a retry), a router never
// passes a DHCP broadcast to another network, every VLAN gets its own pool, and the settings are saved.
// Like the other test files, the engine runs without its clock thread: the tests call Tick() themselves - and, like the
// simulation service, every tick also ticks the PCs' DHCP clients.
public class DhcpTests
{
    // One switch, one router (G0/0 192.168.10.1/24) and three PCs with no address:
    //
    //   PC1 ─┐
    //   PC2 ─┼─ SW1 ── R1 G0/0 192.168.10.1   (pool "Room10": 192.168.10.0/24, gateway .1, not handed out .1-.9)
    //   PC3 ─┘
    private sealed class Lan
    {
        public Network Network { get; } = new("Test");
        public SimulationEngine Engine { get; } = new(action => action());   // "run it at once" - no UI thread in a test
        public Switch Sw { get; }
        public Router R1 { get; }
        public EndDevice Pc1 { get; }
        public EndDevice Pc2 { get; }
        public EndDevice Pc3 { get; }
        public NetworkInterface RouterPort { get; }

        // Every frame put on a cable, and every drop with its reason
        public List<EthernetFrame> Sent { get; } = [];
        public List<(string Device, string? Reason)> Dropped { get; } = [];

        // Purpose:       Builds the network (with the pool when withPool) and makes every tick tick the DHCP clients too.
        // Precondition:  receives withPool - false for a router with no pool.
        // Postcondition: returns nothing (a constructor).
        public Lan(bool withPool = true)
        {
            Sw = (Switch)Add(Network, DeviceType.Switch, "SW1");
            R1 = (Router)Add(Network, DeviceType.Router, "R1");
            Pc1 = (EndDevice)Add(Network, DeviceType.Pc, "PC1");
            Pc2 = (EndDevice)Add(Network, DeviceType.Pc, "PC2");
            Pc3 = (EndDevice)Add(Network, DeviceType.Pc, "PC3");

            Cable(Network, Pc1, Sw);
            Cable(Network, Pc2, Sw);
            Cable(Network, Pc3, Sw);
            (RouterPort, _) = Cable(Network, R1, Sw);
            SetIp(RouterPort, "192.168.10.1/24");

            if (withPool)
                R1.DhcpServer.AddPool(Pool("Room10", "192.168.10.0", 24, "192.168.10.1", "192.168.10.1", "192.168.10.9"));

            // Like SimulationService.OnTicked: every tick also ticks every PC's DHCP clients
            Engine.Ticked += (_, now) =>
            {
                foreach (var pc in Network.Devices.OfType<EndDevice>())
                    pc.Dhcp.OnTick(now, Engine);
            };
            Engine.FrameSent += (_, e) => Sent.Add(e.Frame);
            Engine.FrameDropped += (_, e) => Dropped.Add((e.Device.Name, e.Reason));
        }

        // Purpose:       Sets a PC's port to DHCP and starts it (like choosing DHCP in IP SETTINGS).
        // Precondition:  receives pc.
        // Postcondition: returns the port.
        public NetworkInterface UseDhcp(EndDevice pc)
        {
            var port = Port(pc);
            pc.Dhcp.Enable(port).Start(Engine.SimulationTime, Engine);
            return port;
        }

        // Purpose:       Ticks the clock a number of times.
        // Precondition:  receives ticks - how many (0.4 s each).
        // Postcondition: returns nothing.
        public void Run(int ticks)
        {
            for (int i = 0; i < ticks; i++)
                Engine.Tick();
        }

        // Purpose:       A PC's only Ethernet port.
        // Precondition:  receives pc.
        // Postcondition: returns the port.
        public static NetworkInterface Port(NetworkDevice pc) => pc.Interfaces.First(p => p.MacAddress is not null);
    }

    // Purpose:       Builds a pool from text values (shorter tests).
    // Precondition:  receives the values; lease - minutes (one day by default).
    // Postcondition: returns the checked pool.
    private static DhcpPool Pool(string name, string network, int prefix, string? gateway, string? excludedFrom, string? excludedTo,
        int leaseMinutes = 1440) =>
        DhcpPool.Create(name, IPv4Address.Parse(network), SubnetMask.FromPrefixLength(prefix),
            gateway is null ? null : IPv4Address.Parse(gateway), null,
            excludedFrom is null ? null : IPv4Address.Parse(excludedFrom),
            excludedTo is null ? null : IPv4Address.Parse(excludedTo),
            TimeSpan.FromMinutes(leaseMinutes));

    // ----- Getting an address -----

    [Fact]
    // Purpose:       Test - a PC set to DHCP gets the first address after the excluded range, the mask and the gateway.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_PC_gets_its_address_mask_and_gateway()
    {
        var lan = new Lan();
        var port = lan.UseDhcp(lan.Pc1);

        lan.Run(20);

        Assert.Equal("192.168.10.10/24", port.IPv4Configuration!.Cidr);
        Assert.Equal(IPv4Address.Parse("192.168.10.1"), port.IPv4DefaultGateway);
        Assert.Equal(DhcpClientState.Bound, lan.Pc1.Dhcp.For(port)!.State);
    }

    [Fact]
    // Purpose:       Test - the conversation is exactly Discover, Offer, Request, Ack ("DORA"), in that order.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_conversation_is_Discover_Offer_Request_Ack()
    {
        var lan = new Lan();
        lan.UseDhcp(lan.Pc1);

        lan.Run(20);

        // Every DHCP message that went on a cable, in order, each kind once (the switch passes each on - "Distinct")
        var kinds = lan.Sent
            .Select(f => (f.Payload as Ipv4Packet)?.Payload as UdpDatagram)
            .Select(d => (d?.Payload as DhcpMessage)?.Type)
            .Where(t => t is not null)
            .Distinct()
            .ToList();
        Assert.Equal([DhcpMessageType.Discover, DhcpMessageType.Offer, DhcpMessageType.Request, DhcpMessageType.Ack], kinds);
    }

    [Fact]
    // Purpose:       Test - two PCs get two different addresses, and the router remembers both leases.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Two_PCs_never_get_the_same_address()
    {
        var lan = new Lan();
        var port1 = lan.UseDhcp(lan.Pc1);
        var port2 = lan.UseDhcp(lan.Pc2);

        lan.Run(30);

        Assert.NotEqual(port1.IPv4Configuration!.Address, port2.IPv4Configuration!.Address);
        Assert.Equal(2, lan.R1.DhcpServer.GetBindings(lan.Engine.SimulationTime).Count);
    }

    [Fact]
    // Purpose:       Test - an address from DHCP works: the PC pings a PC with a typed (static) address.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_DHCP_address_works_for_ping()
    {
        var lan = new Lan();
        lan.UseDhcp(lan.Pc1);
        SetIp(Lan.Port(lan.Pc2), "192.168.10.200/24");
        lan.Run(20);

        var ping = new PingSession(lan.Pc1, lan.Pc1.Ip, IPv4Address.Parse("192.168.10.200"), identifier: 1, count: 1);
        lan.Engine.Ticked += (_, now) => ping.OnTick(now);
        ping.Start(lan.Engine, lan.Engine.SimulationTime);
        for (int i = 0; i < 200 && !ping.IsFinished; i++)
            lan.Engine.Tick();

        Assert.Equal(1, ping.Received);
    }

    // ----- What is not handed out -----

    [Fact]
    // Purpose:       Test - when the pool has one free address left, the second PC gets nothing (the pool is full).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_full_pool_hands_out_nothing_more()
    {
        var lan = new Lan(withPool: false);
        lan.R1.DhcpServer.AddPool(Pool("Tiny", "192.168.10.0", 24, "192.168.10.1", "192.168.10.1", "192.168.10.253"));   // only .254 left
        var port1 = lan.UseDhcp(lan.Pc1);
        lan.Run(20);
        var port2 = lan.UseDhcp(lan.Pc2);
        lan.Run(20);

        Assert.Equal(IPv4Address.Parse("192.168.10.254"), port1.IPv4Configuration!.Address);
        Assert.Null(port2.IPv4Configuration);
    }

    [Fact]
    // Purpose:       Test - no DHCP server (no pool): the PC stays without an address and asks again after 10 seconds.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void No_server_means_no_address_and_a_retry()
    {
        var lan = new Lan(withPool: false);
        var port = lan.UseDhcp(lan.Pc1);

        lan.Run(30);   // 12 seconds - more than one retry interval

        Assert.Null(port.IPv4Configuration);
        Assert.Contains("No DHCP server answered yet", lan.Pc1.Dhcp.For(port)!.Status);
    }

    [Fact]
    // Purpose:       Test - a router never passes a DHCP broadcast to its other network: a PC there gets nothing, and the
    //                PCs of the first network never even hear it.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_router_keeps_DHCP_inside_each_network()
    {
        var lan = new Lan();
        var pc4 = (EndDevice)Add(lan.Network, DeviceType.Pc, "PC4");
        var (farPort, _) = Cable(lan.Network, lan.R1, pc4, crossover: true);
        SetIp(farPort, "10.0.0.1/24");   // no pool for 10.0.0.0/24
        var pc4Port = lan.UseDhcp(pc4);

        lan.Run(20);

        Assert.Null(pc4Port.IPv4Configuration);
        Assert.DoesNotContain(lan.Dropped, d => d.Device is "PC1" or "PC2" or "PC3");   // nothing reached the first network
    }

    // ----- The lease -----

    [Fact]
    // Purpose:       Test - at half the lease the PC asks to extend it, and keeps its address with a new end time.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_lease_is_extended_at_half_its_time()
    {
        var lan = new Lan(withPool: false);
        lan.R1.DhcpServer.AddPool(Pool("Short", "192.168.10.0", 24, "192.168.10.1", "192.168.10.1", "192.168.10.9", leaseMinutes: 1));
        var port = lan.UseDhcp(lan.Pc1);
        lan.Run(10);
        var firstEnd = lan.Pc1.Dhcp.For(port)!.LeaseEndsAt!.Value;

        lan.Run(100);   // 40 seconds - past half the minute

        var client = lan.Pc1.Dhcp.For(port)!;
        Assert.Equal(DhcpClientState.Bound, client.State);
        Assert.True(client.LeaseEndsAt > firstEnd);                               // extended
        Assert.Equal("192.168.10.10/24", port.IPv4Configuration!.Cidr);          // the same address
    }

    [Fact]
    // Purpose:       Test - when the lease ends with no server to extend it (the router's cable was pulled), the address
    //                is taken off the port and the PC starts asking again.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void An_ended_lease_takes_the_address_off()
    {
        var lan = new Lan(withPool: false);
        lan.R1.DhcpServer.AddPool(Pool("Short", "192.168.10.0", 24, "192.168.10.1", "192.168.10.1", "192.168.10.9", leaseMinutes: 1));
        var port = lan.UseDhcp(lan.Pc1);
        lan.Run(10);
        Assert.NotNull(port.IPv4Configuration);

        lan.Network.RemoveConnection(lan.RouterPort.Connection!);   // the server is gone
        lan.Run(200);                                               // 80 seconds - past the minute

        Assert.Null(port.IPv4Configuration);
        Assert.NotEqual(DhcpClientState.Bound, lan.Pc1.Dhcp.For(port)!.State);
    }

    // ----- VLANs -----

    [Fact]
    // Purpose:       Test - with a router on a stick (step 22.2), every VLAN gets addresses from its OWN pool.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Every_VLAN_gets_its_own_pool()
    {
        var network = new Network("Test");
        var engine = new SimulationEngine(action => action());
        var sw = (Switch)Add(network, DeviceType.Switch, "SW1");
        var r1 = (Router)Add(network, DeviceType.Router, "R1");
        var pc10 = (EndDevice)Add(network, DeviceType.Pc, "PC10");
        var pc20 = (EndDevice)Add(network, DeviceType.Pc, "PC20");

        var (p10, s10) = Cable(network, pc10, sw);
        var (p20, s20) = Cable(network, pc20, sw);
        sw.SetPortVlan(s10, SwitchPortVlanSettings.Access(10));
        sw.SetPortVlan(s20, SwitchPortVlanSettings.Access(20));
        var (routerPort, trunk) = Cable(network, r1, sw);
        sw.SetPortVlan(trunk, SwitchPortVlanSettings.Trunk(AllowedVlans.All));
        SetIp(r1.AddSubinterface(routerPort, 10), "192.168.10.1/24");
        SetIp(r1.AddSubinterface(routerPort, 20), "192.168.20.1/24");
        r1.DhcpServer.AddPool(Pool("Room10", "192.168.10.0", 24, "192.168.10.1", "192.168.10.1", "192.168.10.9"));
        r1.DhcpServer.AddPool(Pool("Room20", "192.168.20.0", 24, "192.168.20.1", "192.168.20.1", "192.168.20.9"));

        engine.Ticked += (_, now) => { pc10.Dhcp.OnTick(now, engine); pc20.Dhcp.OnTick(now, engine); };
        pc10.Dhcp.Enable(p10).Start(engine.SimulationTime, engine);
        pc20.Dhcp.Enable(p20).Start(engine.SimulationTime, engine);
        for (int i = 0; i < 30; i++)
            engine.Tick();

        Assert.Equal("192.168.10.10/24", p10.IPv4Configuration!.Cidr);
        Assert.Equal("192.168.20.10/24", p20.IPv4Configuration!.Cidr);
        Assert.Equal(IPv4Address.Parse("192.168.20.1"), p20.IPv4DefaultGateway);
    }

    // ----- Settings -----

    [Fact]
    // Purpose:       Test - bad pools are refused with a reason; a second pool with the same name or network too.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Bad_pools_are_refused()
    {
        var lan = new Lan();   // already has "Room10" for 192.168.10.0/24

        Assert.Throws<DomainException>(() => Pool("bad name!", "192.168.20.0", 24, null, null, null));               // characters
        Assert.Throws<DomainException>(() => Pool("A", "192.168.20.5", 24, null, null, null));                       // not a network
        Assert.Throws<DomainException>(() => Pool("A", "192.168.20.0", 24, "10.0.0.1", null, null));                 // gateway outside
        Assert.Throws<DomainException>(() => Pool("A", "192.168.20.0", 24, null, "192.168.20.9", "192.168.20.1"));   // backwards
        Assert.Throws<DomainException>(() => Pool("A", "192.168.20.0", 24, null, null, null, leaseMinutes: 0));      // lease
        Assert.Throws<DomainException>(() => lan.R1.DhcpServer.AddPool(Pool("room10", "192.168.30.0", 24, null, null, null)));   // name
        Assert.Throws<DomainException>(() => lan.R1.DhcpServer.AddPool(Pool("Other", "192.168.10.0", 24, null, null, null)));   // network
    }

    [Fact]
    // Purpose:       Test - the router's pools and the PCs' DHCP ports are saved with the project; the address a PC got
    //                is not a setting (after loading it asks again).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Pools_and_DHCP_ports_are_saved()
    {
        var lan = new Lan();
        var port = lan.UseDhcp(lan.Pc1);
        lan.Run(20);

        var snapshot = NetworkSnapshotWriter.ToSnapshot(lan.Network, new Dictionary<EntityId, (double X, double Y)>());
        var loaded = NetworkSnapshotReader.FromSnapshot(snapshot);
        var r1 = (Router)loaded.GetDevice(lan.R1.Id)!;
        var pc1 = (EndDevice)loaded.GetDevice(lan.Pc1.Id)!;

        var pool = Assert.Single(r1.DhcpServer.Pools);
        Assert.Equal("Room10", pool.Name);
        Assert.Equal(IPv4Address.Parse("192.168.10.9"), pool.ExcludedTo);
        Assert.True(pc1.Dhcp.Uses(Lan.Port(pc1)));
        Assert.Empty(r1.DhcpServer.GetBindings(TimeSpan.Zero));   // the leases start empty
    }

    [Fact]
    // Purpose:       Test - switching a DHCP port back to Static takes the DHCP address off.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Back_to_static_takes_the_DHCP_address_off()
    {
        var lan = new Lan();
        var port = lan.UseDhcp(lan.Pc1);
        lan.Run(20);

        Assert.True(lan.Pc1.Dhcp.Disable(port));

        Assert.Null(port.IPv4Configuration);
        Assert.False(lan.Pc1.Dhcp.Uses(port));
    }

    // ----- UDP -----

    [Fact]
    // Purpose:       Test - a UDP datagram for a port nobody listens on is dropped, with the port in the reason.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_datagram_for_a_port_nobody_listens_on_is_dropped()
    {
        var lan = new Lan();
        var pc2Port = Lan.Port(lan.Pc2);
        SetIp(Lan.Port(lan.Pc1), "192.168.10.100/24");
        SetIp(pc2Port, "192.168.10.200/24");

        // A DHCP message sent to UDP port 9999 of PC2 - PC2 has nothing there
        lan.Pc1.Ip.SendDirect(Lan.Port(lan.Pc1), pc2Port.MacAddress!.Value, IPv4Address.Parse("192.168.10.100"),
            IPv4Address.Parse("192.168.10.200"),
            new UdpDatagram(5000, 9999, DhcpMessage.Discover(1, Lan.Port(lan.Pc1).MacAddress!.Value)), lan.Engine);
        lan.Run(5);

        Assert.Contains(lan.Dropped, d => d.Device == "PC2" && d.Reason == "no program listens on UDP port 9999 here");
    }
}
