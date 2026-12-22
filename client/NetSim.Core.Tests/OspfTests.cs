using NetSim.Core.Common;              // EntityId
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // DeviceType, NetworkDevice, Router, IIpDevice
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address
using NetSim.Core.Persistence;         // NetworkSnapshotWriter, NetworkSnapshotReader
using NetSim.Core.Routing;             // OspfProcess, OspfHello, OspfNeighborState, NetworkPrefix, RouteKind
using NetSim.Core.Simulation;          // SimulationEngine, PingSession, Ipv4Packet, IpProtocol
using NetSim.Core.Topology;            // Network
using static NetSim.Core.Tests.TestNetwork;   // Add, Cable, SetIp - the shared helpers

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Steps 25.5-25.7: tests of OSPF - neighbors with Hello (Full, gone after 40 seconds), the map letters reach every
// router, Dijkstra picks the CHEAPEST way (not the one with the fewest routers), a broken cable is gone round at once,
// OSPF (110) beats RIP (120), and the settings are saved.
// Like the other test files, the engine runs without its clock thread: the tests call Tick() themselves.
public class OspfTests
{
    // Three routers in a triangle; router C also has the network 172.16.0.0/24 (on a subinterface of its port towards B,
    // so it needs no extra cable):
    //   A G0/0 10.0.12.1 ── 10.0.12.2 B ;  A G0/1 10.0.13.1 ── 10.0.13.3 C ;  B 10.0.23.2 ── 10.0.23.3 C
    private sealed class Triangle
    {
        public Network Network { get; } = new("Test");
        public SimulationEngine Engine { get; } = new(action => action());   // "run it at once" - no UI thread in a test
        public Router A { get; }
        public Router B { get; }
        public Router C { get; }
        public NetworkInterface AToB { get; }
        public NetworkInterface AToC { get; }

        // Every frame that was sent, with the device - filled by the engine's event
        public List<(NetworkDevice Device, EthernetFrame Frame)> Sent { get; } = [];

        // Purpose:       Builds the triangle and turns the protocols on for every network.
        // Precondition:  receives ospf, rip - which protocols to turn on.
        // Postcondition: returns nothing (a constructor).
        public Triangle(bool ospf = true, bool rip = false)
        {
            A = (Router)Add(Network, DeviceType.Router, "A");
            B = (Router)Add(Network, DeviceType.Router, "B");
            C = (Router)Add(Network, DeviceType.Router, "C");

            var (aToB, bToA) = Cable(Network, A, B, crossover: true);
            var (aToC, cToA) = Cable(Network, A, C, crossover: true);
            var (bToC, cToB) = Cable(Network, B, C, crossover: true);
            (AToB, AToC) = (aToB, aToC);

            SetIp(aToB, "10.0.12.1/24"); SetIp(bToA, "10.0.12.2/24");
            SetIp(aToC, "10.0.13.1/24"); SetIp(cToA, "10.0.13.3/24");
            SetIp(bToC, "10.0.23.2/24"); SetIp(cToB, "10.0.23.3/24");
            SetIp(C.AddSubinterface(cToB, 50), "172.16.0.1/24");

            foreach (var router in new[] { A, B, C })
            {
                foreach (var prefix in router.Interfaces.Select(NetworkPrefix.OfPort).OfType<NetworkPrefix>())
                {
                    if (ospf) router.Ospf.Enable(prefix);
                    if (rip) router.Rip.Enable(prefix);
                }
            }

            Engine.FrameSent += (_, e) => Sent.Add((e.Device, e.Frame));
            Engine.Ticked += (_, now) =>
            {
                foreach (var router in new[] { A, B, C })
                    router.OnTick(now, Engine);
            };
        }

        // Purpose:       Lets the simulation run.
        // Precondition:  receives seconds - of simulation time.
        // Postcondition: returns nothing - that much time passed.
        public void Run(double seconds)
        {
            var end = Engine.SimulationTime + TimeSpan.FromSeconds(seconds);
            while (Engine.SimulationTime < end)
                Engine.Tick();
        }

        // Purpose:       The line a router uses for an address right now.
        // Precondition:  receives router; address.
        // Postcondition: returns the routing table line chosen (the same rule as when a letter is sent).
        public RouteEntry Used(Router router, string address)
        {
            var target = IPv4Address.Parse(address);
            return router.Routing.GetEntries(router.Interfaces)
                .Where(e => e.IsActive && !e.IsOverruled && e.Mask.NetworkOf(target) == e.Network)
                .OrderByDescending(e => e.Mask.PrefixLength)
                .ThenBy(e => e.Kind.AdministrativeDistance())
                .ThenBy(e => e.Metric)
                .First();
        }

        // Purpose:       A router pings an address, and the clock ticks until the ping ends.
        // Precondition:  receives device; target.
        // Postcondition: returns the finished ping.
        public PingSession Ping(Router device, string target)
        {
            var session = new PingSession(device, device.Ip, IPv4Address.Parse(target), identifier: 1);
            Engine.Ticked += (_, now) => session.OnTick(now);
            session.Start(Engine, Engine.SimulationTime);

            for (int i = 0; i < 2000 && !session.IsFinished; i++)
                Engine.Tick();

            return session;
        }
    }

    // Every test below: Purpose = its name; Precondition: receives nothing; Postcondition: returns nothing (passes or fails)

    [Fact]
    // Purpose: neighbors - each router hears the other two, both Full; the Router ID is the highest address.
    public void Routers_become_Full_neighbors_with_Hello()
    {
        var net = new Triangle();
        net.Run(15);

        Assert.Equal("10.0.13.1", net.A.Ospf.RouterId.ToString());
        Assert.Equal("172.16.0.1", net.C.Ospf.RouterId.ToString());   // a subinterface's address counts too
        Assert.Equal(2, net.A.Ospf.Neighbors.Count);
        Assert.All(net.A.Ospf.Neighbors, n => Assert.Equal(OspfNeighborState.Full, n.State));
        Assert.Contains(net.A.Ospf.Neighbors, n => n.RouterId.ToString() == "10.0.23.2" && n.Port == net.AToB);
    }

    [Fact]
    // Purpose: a Hello goes to 224.0.0.5, straight on IP (protocol 89), with TTL 1, about every 10 seconds.
    public void A_Hello_goes_to_the_OSPF_group_every_10_seconds()
    {
        var net = new Triangle();
        net.Run(15);
        net.Sent.Clear();
        net.Run(30);

        var hellos = net.Sent.Where(s => s.Device == net.A && s.Frame.Payload is Ipv4Packet { Payload: OspfHello }).ToList();
        Assert.Equal(6, hellos.Count);   // 3 rounds x 2 ports
        var packet = (Ipv4Packet)hellos[0].Frame.Payload;
        Assert.Equal("224.0.0.5", packet.Destination.ToString());
        Assert.Equal(IpProtocol.Ospf, packet.Payload.Protocol);
        Assert.Equal(1, packet.Ttl);
        Assert.Equal("01:00:5E:00:00:05", hellos[0].Frame.Destination.ToString());
    }

    [Fact]
    // Purpose: a neighbor that stops saying Hello is gone after 40 seconds.
    public void A_silent_neighbor_is_gone_after_40_seconds()
    {
        var net = new Triangle();
        net.Run(15);
        net.B.SetIpRouting(false);   // B stops talking

        net.Run(30);
        Assert.Contains(net.A.Ospf.Neighbors, n => n.RouterId.ToString() == "10.0.23.2");
        net.Run(15);
        Assert.DoesNotContain(net.A.Ospf.Neighbors, n => n.RouterId.ToString() == "10.0.23.2");
    }

    [Fact]
    // Purpose: every router holds the same map - one letter from each of the three - and the flooding stops.
    public void Every_router_holds_the_same_map_and_the_flooding_stops()
    {
        var net = new Triangle();
        net.Run(20);

        foreach (var router in new[] { net.A, net.B, net.C })
            Assert.Equal(3, router.Ospf.Database.Count);

        var a = net.A.Ospf.Database.OrderBy(l => l.RouterId.Value).ToList();
        var c = net.C.Ospf.Database.OrderBy(l => l.RouterId.Value).ToList();
        Assert.All(a.Zip(c), pair => Assert.True(pair.First.SaysTheSameAs(pair.Second) && pair.First.Sequence == pair.Second.Sequence));

        net.Sent.Clear();
        net.Run(30);
        Assert.All(net.Sent, s => Assert.IsType<OspfHello>(((Ipv4Packet)s.Frame.Payload).Payload));   // only Hellos now
    }

    [Fact]
    // Purpose: O lines - A reaches 172.16.0.0 straight through C at cost 2, and a ping passes.
    public void Dijkstra_gives_O_lines_and_a_ping_passes()
    {
        var net = new Triangle();
        net.Run(20);

        var line = net.Used(net.A, "172.16.0.1");
        Assert.Equal(RouteKind.Ospf, line.Kind);
        Assert.Equal(2, line.Metric);   // A -> C (1) + the network on C (1)
        Assert.Equal("10.0.13.3", line.NextHop.ToString());
        Assert.StartsWith("O  172.16.0.0/24 [110/2]", line.ToString());

        Assert.Equal(4, net.Ping(net.A, "172.16.0.1").Received);
    }

    [Fact]
    // Purpose: the CHEAPEST way wins, not the shortest - with cost 100 on A's port to C, A goes round through B (cost 3).
    public void The_cheapest_way_wins_not_the_one_with_fewest_routers()
    {
        var net = new Triangle();
        net.A.Ospf.SetCost(net.AToC, 100);
        net.Run(20);

        var line = net.Used(net.A, "172.16.0.1");
        Assert.Equal("10.0.12.2", line.NextHop.ToString());
        Assert.Equal(3, line.Metric);   // A -> B (1) + B -> C (1) + the network (1)
    }

    [Fact]
    // Purpose: a cable breaks - the routers write new letters and work the way out again within seconds (no 180
    //          seconds like RIP).
    public void A_broken_cable_is_gone_round_at_once()
    {
        var net = new Triangle();
        net.Run(20);

        net.Network.RemoveConnection(net.AToC.Connection!);
        net.Run(2);

        var line = net.Used(net.A, "172.16.0.1");
        Assert.Equal("10.0.12.2", line.NextHop.ToString());
        Assert.Equal(3, line.Metric);
        Assert.Equal(4, net.Ping(net.A, "172.16.0.1").Received);
    }

    [Fact]
    // Purpose: RIP and OSPF on the same routers - with a slow (cost 100) direct link, RIP counts routers and goes straight
    //          to C, OSPF goes round through B; OSPF (110) is more trusted than RIP (120), so the O line is used.
    public void RIP_counts_routers_and_OSPF_counts_cost_and_OSPF_wins()
    {
        var net = new Triangle(ospf: true, rip: true);
        net.A.Ospf.SetCost(net.AToC, 100);
        net.Run(65);

        var lines = net.A.Routing.GetEntries(net.A.Interfaces).Where(e => e.Network == IPv4Address.Parse("172.16.0.0")).ToList();
        var rip = lines.Single(e => e.Kind == RouteKind.Rip);
        var ospf = lines.Single(e => e.Kind == RouteKind.Ospf);

        Assert.Equal("10.0.13.3", rip.NextHop.ToString());    // one router away - straight to C
        Assert.True(rip.IsOverruled);                         // but not used
        Assert.Equal("10.0.12.2", ospf.NextHop.ToString());   // the cheaper way
        Assert.Equal(RouteKind.Ospf, net.Used(net.A, "172.16.0.1").Kind);
    }

    [Fact]
    // Purpose: a typed Router ID is used; a bad Router ID or cost is refused.
    public void A_typed_Router_ID_is_used_and_bad_values_are_refused()
    {
        var net = new Triangle();
        net.A.Ospf.SetManualRouterId(IPv4Address.Parse("1.1.1.1"));
        net.Run(20);

        Assert.Equal("1.1.1.1", net.A.Ospf.RouterId.ToString());
        Assert.Contains(net.B.Ospf.Neighbors, n => n.RouterId.ToString() == "1.1.1.1");
        Assert.Throws<DomainException>(() => net.A.Ospf.SetManualRouterId(IPv4Address.Parse("224.0.0.5")));
        Assert.Throws<DomainException>(() => net.A.Ospf.SetCost(net.AToC, 0));
        Assert.Throws<DomainException>(() => net.A.Ospf.SetCost(net.AToC, 70000));
        Assert.Throws<DomainException>(() => net.A.Ospf.SetCost(net.B.Interfaces.First(), 5));   // not A's port
    }

    [Fact]
    // Purpose: the default costs follow the port's kind (Gigabit 1, Ethernet 10, Serial 64), and a typed cost can be taken
    //          back.
    public void Default_costs_follow_the_kind_of_port()
    {
        var net = new Triangle();
        Assert.Equal(1, net.A.Ospf.CostOf(net.AToB));
        Assert.Equal(64, OspfProcess.DefaultCost(net.A.Interfaces.Single(p => p.InterfaceType == InterfaceType.Serial)));

        var pc = Add(net.Network, DeviceType.Pc, "PC");
        Assert.Equal(10, OspfProcess.DefaultCost(pc.Interfaces.First()));   // a PC's Ethernet port - 10 Mbps

        net.A.Ospf.SetCost(net.AToB, 7);
        Assert.True(net.A.Ospf.HasManualCost(net.AToB));
        net.A.Ospf.SetCost(net.AToB, null);
        Assert.Equal(1, net.A.Ospf.CostOf(net.AToB));
    }

    [Fact]
    // Purpose: OSPF's networks, typed Router ID and typed costs are saved; the map and the neighbors are not.
    public void OSPF_settings_are_saved_and_the_map_is_not()
    {
        var net = new Triangle();
        net.A.Ospf.SetManualRouterId(IPv4Address.Parse("1.1.1.1"));
        net.A.Ospf.SetCost(net.AToC, 100);
        net.Run(20);

        var snapshot = NetworkSnapshotWriter.ToSnapshot(net.Network, new Dictionary<EntityId, (double X, double Y)>());
        var reader = NetworkSnapshotReader.FromSnapshot(snapshot);
        var a = (Router)reader.GetDevice(net.A.Id)!;
        var b = (Router)reader.GetDevice(net.B.Id)!;

        Assert.Equal(net.A.Ospf.EnabledNetworks, a.Ospf.EnabledNetworks);
        Assert.Equal("1.1.1.1", a.Ospf.ManualRouterId.ToString());
        Assert.Equal(100, a.Ospf.CostOf(a.Interfaces.Single(p => p.Name == net.AToC.Name)));
        Assert.Empty(a.Ospf.Database);
        Assert.Empty(a.Ospf.Neighbors);
        Assert.Null(b.Ospf.ManualRouterId);   // automatic
    }

    [Fact]
    // Purpose: a router that starts again (OSPF turned off and on) gets its letters accepted again - its new letter has a
    //          bigger number than the old one the others still hold.
    public void A_router_that_starts_again_is_believed_again()
    {
        var net = new Triangle();
        net.Run(20);

        net.C.SetIpRouting(false);
        net.Run(2);
        net.C.SetIpRouting(true);
        net.Run(20);

        var cLetterAtA = net.A.Ospf.Database.Single(l => l.RouterId == net.C.Ospf.RouterId);
        var cOwn = net.C.Ospf.Database.Single(l => l.RouterId == net.C.Ospf.RouterId);
        Assert.Equal(cOwn.Sequence, cLetterAtA.Sequence);
        Assert.Equal(RouteKind.Ospf, net.Used(net.A, "172.16.0.1").Kind);
    }
}
