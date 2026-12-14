using NetSim.Core.Common;              // EntityId
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // DeviceType, NetworkDevice, Router, IIpDevice
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, SubnetMask
using NetSim.Core.Persistence;         // NetworkSnapshotWriter, NetworkSnapshotReader
using NetSim.Core.Routing;             // StaticRoute, RouteKind
using NetSim.Core.Simulation;          // SimulationEngine, PingSession, IpHandler
using NetSim.Core.Topology;            // Network
using static NetSim.Core.Tests.TestNetwork;   // Add, Cable, SetIp - the shared helpers

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 21: tests of routing - a router passes packets between networks (1 off the TTL, a new envelope), its connected
// lines appear by themselves, static routes (and the default route) reach networks behind another router, the most exact
// line wins, a missing route or a TTL that runs out comes back as an ICMP error, IP routing can be turned off, and the
// static routes are saved with the project.
// Like the other test files, the engine runs without its clock thread: the tests call Tick() themselves.
public class RoutingTests
{
    // Two routers, three networks (each link is a crossover cable - two devices of the same kind, or a PC and a router):
    //
    //   PC1 192.168.1.10 ── R1 G0/0 192.168.1.1 | R1 G0/1 10.0.0.1 ── R2 G0/0 10.0.0.2 | R2 G0/1 172.16.0.1 ── PC5 172.16.0.50
    //       (network A: 192.168.1.0/24)              (network B: 10.0.0.0/24)              (network C: 172.16.0.0/24)
    private sealed class TwoRouters
    {
        public Network Network { get; } = new("Test");
        public SimulationEngine Engine { get; } = new(action => action());   // "run it at once" - no UI thread in a test
        public NetworkDevice Pc1 { get; }
        public Router R1 { get; }
        public Router R2 { get; }
        public NetworkDevice Pc5 { get; }
        public NetworkInterface R1FarPort { get; }   // R1's port in network B

        // Every drop with its reason - filled by the engine's event
        public List<(string Device, string? Reason)> Dropped { get; } = [];

        // Purpose:       Builds the network and starts recording.
        // Precondition:  receives nothing.
        // Postcondition: returns nothing (a constructor).
        public TwoRouters()
        {
            Pc1 = Add(Network, DeviceType.Pc, "PC1");
            R1 = (Router)Add(Network, DeviceType.Router, "R1");
            R2 = (Router)Add(Network, DeviceType.Router, "R2");
            Pc5 = Add(Network, DeviceType.Pc, "PC5");

            var (pc1Port, r1Near) = Cable(Network, Pc1, R1, crossover: true);
            var (r1Far, r2Near) = Cable(Network, R1, R2, crossover: true);
            var (r2Far, pc5Port) = Cable(Network, R2, Pc5, crossover: true);
            R1FarPort = r1Far;

            SetIp(pc1Port, "192.168.1.10/24", gateway: "192.168.1.1");
            SetIp(r1Near, "192.168.1.1/24");
            SetIp(r1Far, "10.0.0.1/24");
            SetIp(r2Near, "10.0.0.2/24");
            SetIp(r2Far, "172.16.0.1/24");
            SetIp(pc5Port, "172.16.0.50/24", gateway: "172.16.0.1");

            Engine.FrameDropped += (_, e) => Dropped.Add((e.Device.Name, e.Reason));
        }

        // Purpose:       Adds the two static routes that make A and C reach each other (one on each router).
        // Precondition:  receives nothing.
        // Postcondition: returns nothing - R1 knows C through R2, and R2 knows A through R1.
        public void AddRoutesBothWays()
        {
            R1.AddStaticRoute(Route("172.16.0.0", 24, "10.0.0.2"));
            R2.AddStaticRoute(Route("192.168.1.0", 24, "10.0.0.1"));
        }

        // Purpose:       A device pings an address, and the clock ticks until the ping ends (like PingTests).
        // Precondition:  receives device; target; count - attempts; ttl - the TTL to start with, or null.
        // Postcondition: returns the finished ping.
        public PingSession Ping(NetworkDevice device, string target, int count = PingSession.DefaultCount, int? ttl = null)
        {
            var session = new PingSession(device, ((IIpDevice)device).Ip, IPv4Address.Parse(target), identifier: 1, count, ttl: ttl);
            Engine.Ticked += (_, now) => session.OnTick(now);
            session.Start(Engine, Engine.SimulationTime);

            for (int i = 0; i < 2000 && !session.IsFinished; i++)
                Engine.Tick();

            return session;
        }
    }

    // Purpose:       Builds a static route from text values (shorter tests).
    // Precondition:  receives network, prefix - e.g. "172.16.0.0", 24; nextHop - e.g. "10.0.0.2".
    // Postcondition: returns the checked route.
    private static StaticRoute Route(string network, int prefix, string nextHop) =>
        StaticRoute.Create(IPv4Address.Parse(network), SubnetMask.FromPrefixLength(prefix), IPv4Address.Parse(nextHop));

    // ----- Connected networks -----

    [Fact]
    // Purpose:       Test - a ping to the router on the far side of R1 passes ONE router: the answer starts at 255 (a
    //                router) and arrives with 254. (R2 needs a route back to network A - its answer goes there.)
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_ping_through_one_router_takes_one_off_the_TTL()
    {
        var net = new TwoRouters();
        net.R2.AddStaticRoute(Route("192.168.1.0", 24, "10.0.0.1"));   // the way back

        var ping = net.Ping(net.Pc1, "10.0.0.2");   // R2's near port - in network B, connected to R1

        Assert.Equal(4, ping.Received);
        Assert.Contains(ping.Lines, l => l.StartsWith("Reply from 10.0.0.2:") && l.EndsWith("TTL=254"));
    }

    [Fact]
    // Purpose:       Test - a PC's answer through one router: TTL 128 - 1 = 127.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_PC_behind_one_router_answers_with_TTL_127()
    {
        var net = new TwoRouters();
        net.AddRoutesBothWays();

        // From R2 itself to PC1: R2 -> R1 -> PC1, and PC1's answer comes back through R1 only
        var ping = net.Ping(net.R2, "192.168.1.10");

        Assert.Equal(4, ping.Received);
        Assert.Contains(ping.Lines, l => l.StartsWith("Reply from 192.168.1.10:") && l.EndsWith("TTL=127"));
    }

    [Fact]
    // Purpose:       Test - the connected lines appear by themselves, one per working IP port.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Connected_lines_appear_by_themselves()
    {
        var net = new TwoRouters();

        var lines = net.R1.Routing.GetEntries(net.R1.Interfaces);

        Assert.Equal(["C  10.0.0.0/24 is directly connected, G0/1", "C  192.168.1.0/24 is directly connected, G0/0"],
            lines.Select(l => l.ToString()));
    }

    [Fact]
    // Purpose:       Test - unplugging a port's cable takes its connected line away.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void An_unplugged_port_loses_its_connected_line()
    {
        var net = new TwoRouters();

        net.Network.RemoveConnection(net.R1FarPort.Connection!);

        Assert.Single(net.R1.Routing.GetEntries(net.R1.Interfaces));
    }

    // ----- Static routes -----

    [Fact]
    // Purpose:       Test - without a static route, R1 does not know network C: the ping gets "Destination net
    //                unreachable" from R1 (an ICMP error), and counts as lost.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Without_a_route_the_far_network_is_unreachable()
    {
        var net = new TwoRouters();

        var ping = net.Ping(net.Pc1, "172.16.0.50", count: 1);

        Assert.Equal(0, ping.Received);
        Assert.Contains("Reply from 192.168.1.1: Destination net unreachable.", ping.Lines);
        Assert.Contains(net.Dropped, d => d.Device == "R1" && d.Reason == "no route to 172.16.0.50");
    }

    [Fact]
    // Purpose:       Test - static routes on BOTH routers: the ping crosses two routers, and the answer arrives with
    //                TTL 126.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Static_routes_both_ways_make_two_routers_work()
    {
        var net = new TwoRouters();
        net.AddRoutesBothWays();

        var ping = net.Ping(net.Pc1, "172.16.0.50");

        Assert.Equal(4, ping.Received);
        Assert.Contains(ping.Lines, l => l.StartsWith("Reply from 172.16.0.50:") && l.EndsWith("TTL=126"));
    }

    [Fact]
    // Purpose:       Test - a route in ONE direction only: the question arrives, but the answer has no way back (R2
    //                does not know network A) - the ping times out.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_route_in_one_direction_only_times_out()
    {
        var net = new TwoRouters();
        net.R1.AddStaticRoute(Route("172.16.0.0", 24, "10.0.0.2"));   // there - but not back

        var ping = net.Ping(net.Pc1, "172.16.0.50", count: 1);

        Assert.Equal(0, ping.Received);
        Assert.Contains("Request timed out.", ping.Lines);
        Assert.Contains(net.Dropped, d => d.Device == "R2" && d.Reason == "no route to 192.168.1.10");
    }

    [Fact]
    // Purpose:       Test - the default route 0.0.0.0/0 catches every network that has no other line.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_default_route_catches_everything_else()
    {
        var net = new TwoRouters();
        net.R1.AddStaticRoute(Route("0.0.0.0", 0, "10.0.0.2"));
        net.R2.AddStaticRoute(Route("0.0.0.0", 0, "10.0.0.1"));

        var ping = net.Ping(net.Pc1, "172.16.0.50");

        Assert.Equal(4, ping.Received);
    }

    [Fact]
    // Purpose:       Test - when several lines match, the most exact one (the longest mask) wins.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_most_exact_line_wins()
    {
        var net = new TwoRouters();
        net.R1.AddStaticRoute(Route("0.0.0.0", 0, "10.0.0.7"));
        net.R1.AddStaticRoute(Route("172.16.0.0", 16, "10.0.0.8"));
        net.R1.AddStaticRoute(Route("172.16.5.0", 24, "10.0.0.9"));

        IPv4Address Via(string destination) =>
            net.R1.Routing.ResolveNextHop(net.R1.Interfaces, IPv4Address.Parse(destination)).Address;

        Assert.Equal(IPv4Address.Parse("10.0.0.9"), Via("172.16.5.40"));   // /24 beats /16 and /0
        Assert.Equal(IPv4Address.Parse("10.0.0.8"), Via("172.16.9.9"));    // /16 beats /0
        Assert.Equal(IPv4Address.Parse("10.0.0.7"), Via("8.8.8.8"));       // only /0 matches
    }

    [Fact]
    // Purpose:       Test - a connected line beats a static line for the same network.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_connected_line_beats_a_static_line_for_the_same_network()
    {
        var net = new TwoRouters();
        net.R1.AddStaticRoute(Route("10.0.0.0", 24, "10.0.0.2"));

        var hop = net.R1.Routing.ResolveNextHop(net.R1.Interfaces, IPv4Address.Parse("10.0.0.77"));

        Assert.False(hop.ViaGateway);                              // straight to it - the connected line
        Assert.Equal(IPv4Address.Parse("10.0.0.77"), hop.Address);
    }

    [Fact]
    // Purpose:       Test - a static route whose next hop is in no connected network waits, inactive (no port).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_route_with_an_unreachable_next_hop_is_inactive()
    {
        var net = new TwoRouters();
        net.R1.AddStaticRoute(Route("172.16.0.0", 24, "9.9.9.9"));

        var line = net.R1.Routing.GetEntries(net.R1.Interfaces).Single(e => e.Kind == RouteKind.Static);

        Assert.False(line.IsActive);
        Assert.Throws<DomainException>(() => net.R1.Routing.ResolveNextHop(net.R1.Interfaces, IPv4Address.Parse("172.16.0.50")));
    }

    [Fact]
    // Purpose:       Test - bad routes are refused with a reason: not a network address, the router's own address as
    //                next hop, the same route twice.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Bad_routes_are_refused()
    {
        var net = new TwoRouters();
        net.R1.AddStaticRoute(Route("172.16.0.0", 24, "10.0.0.2"));

        var notNetwork = Assert.Throws<DomainException>(() => Route("172.16.0.5", 24, "10.0.0.2"));
        Assert.Contains("172.16.0.0", notNetwork.Message);   // it says what the network is
        Assert.Throws<DomainException>(() => net.R1.AddStaticRoute(Route("8.8.8.0", 24, "10.0.0.1")));    // its own
        Assert.Throws<DomainException>(() => net.R1.AddStaticRoute(Route("172.16.0.0", 24, "10.0.0.2"))); // twice
    }

    // ----- TTL, and IP routing off -----

    [Fact]
    // Purpose:       Test - two routers that send a network to each other (a loop): the TTL runs out, and the ping
    //                gets "TTL expired in transit".
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_loop_ends_with_TTL_expired_in_transit()
    {
        var net = new TwoRouters();
        net.R1.AddStaticRoute(Route("8.8.8.0", 24, "10.0.0.2"));   // R1: "to R2"
        net.R2.AddStaticRoute(Route("8.8.8.0", 24, "10.0.0.1"));   // R2: "to R1" - a loop

        var ping = net.Ping(net.Pc1, "8.8.8.8", count: 1, ttl: 5);

        Assert.Equal(0, ping.Received);
        Assert.Contains(ping.Lines, l => l.EndsWith("TTL expired in transit."));
    }

    [Fact]
    // Purpose:       Test - with IP routing turned off, the router passes nothing on (but still answers for itself).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void With_IP_routing_off_nothing_is_passed_on()
    {
        var net = new TwoRouters();
        net.R1.SetIpRouting(false);

        var through = net.Ping(net.Pc1, "10.0.0.2", count: 1);
        var itself = net.Ping(net.Pc1, "192.168.1.1", count: 1);

        Assert.Equal(0, through.Received);
        Assert.Contains(net.Dropped, d => d.Device == "R1" && d.Reason!.Contains("IP routing is turned off"));
        Assert.Equal(1, itself.Received);
    }

    // ----- Saving -----

    [Fact]
    // Purpose:       Test - the static routes and the IP routing state are saved with the project and read back.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Static_routes_are_saved_and_loaded()
    {
        var net = new TwoRouters();
        net.R1.AddStaticRoute(Route("172.16.0.0", 24, "10.0.0.2"));
        net.R1.AddStaticRoute(Route("0.0.0.0", 0, "10.0.0.2"));
        net.R1.SetIpRouting(false);

        var snapshot = NetworkSnapshotWriter.ToSnapshot(net.Network, new Dictionary<EntityId, (double X, double Y)>());
        var loaded = (Router)NetworkSnapshotReader.FromSnapshot(snapshot).GetDevice(net.R1.Id)!;

        Assert.Equal(net.R1.Routing.StaticRoutes, loaded.Routing.StaticRoutes);
        Assert.False(loaded.IpRoutingEnabled);
    }
}
