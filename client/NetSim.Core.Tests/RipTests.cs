using NetSim.Core.Common;              // EntityId
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // DeviceType, NetworkDevice, Router, IIpDevice
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, SubnetMask, MacAddress
using NetSim.Core.Persistence;         // NetworkSnapshotWriter, NetworkSnapshotReader
using NetSim.Core.Routing;             // RipProcess, RipMessage, RipRow, NetworkPrefix, RouteKind
using NetSim.Core.Simulation;          // SimulationEngine, PingSession
using NetSim.Core.Topology;            // Network
using static NetSim.Core.Tests.TestNetwork;   // Add, Cable, SetIp - the shared helpers

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25.2: tests of RIP - routers learn far networks from their neighbors (with the right distance), a ping passes with
// no static route, the trust order (C, S, R), the limit of 15, which rows are accepted, the 30 seconds, and saving.
// Like the other test files, the engine runs without its clock thread: the tests call Tick() themselves.
public class RipTests
{
    // Three routers in a row, and a PC at each end:
    //   PC1 192.168.1.10 ── .1 R1 10.0.12.1 ── 10.0.12.2 R2 10.0.23.2 ── 10.0.23.3 R3 .1 ── PC2 172.16.0.10
    private sealed class Chain
    {
        public Network Network { get; } = new("Test");
        public SimulationEngine Engine { get; } = new(action => action());   // "run it at once" - no UI thread in a test
        public NetworkDevice Pc1 { get; }
        public NetworkDevice Pc2 { get; }
        public Router R1 { get; }
        public Router R2 { get; }
        public Router R3 { get; }
        public NetworkInterface R1ToR2 { get; }   // R1's port towards R2
        public NetworkInterface R2ToR1 { get; }   // R2's port towards R1

        // Every frame that was sent - filled by the engine's event
        public List<(NetworkDevice Device, EthernetFrame Frame, TimeSpan Time)> Sent { get; } = [];

        // Purpose:       Builds the network; every tick reaches every router (like SimulationService does).
        // Precondition:  receives rip - true = turn RIP on for every network of every router.
        // Postcondition: returns nothing (a constructor).
        public Chain(bool rip = true)
        {
            Pc1 = Add(Network, DeviceType.Pc, "PC1");
            R1 = (Router)Add(Network, DeviceType.Router, "R1");
            R2 = (Router)Add(Network, DeviceType.Router, "R2");
            R3 = (Router)Add(Network, DeviceType.Router, "R3");
            Pc2 = Add(Network, DeviceType.Pc, "PC2");

            var (pc1Port, r1Lan) = Cable(Network, Pc1, R1, crossover: true);
            (R1ToR2, R2ToR1) = Cable(Network, R1, R2, crossover: true);
            var (r2ToR3, r3ToR2) = Cable(Network, R2, R3, crossover: true);
            // PC first, so R3 uses its next free port
            var (pc2Port, r3Lan) = Cable(Network, Pc2, R3, crossover: true);

            SetIp(pc1Port, "192.168.1.10/24", gateway: "192.168.1.1");
            SetIp(r1Lan, "192.168.1.1/24");
            SetIp(R1ToR2, "10.0.12.1/24");
            SetIp(R2ToR1, "10.0.12.2/24");
            SetIp(r2ToR3, "10.0.23.2/24");
            SetIp(r3ToR2, "10.0.23.3/24");
            SetIp(r3Lan, "172.16.0.1/24");
            SetIp(pc2Port, "172.16.0.10/24", gateway: "172.16.0.1");

            if (rip)
            {
                foreach (var router in new[] { R1, R2, R3 })
                    EnableEverywhere(router);
            }

            Engine.FrameSent += (_, e) => Sent.Add((e.Device, e.Frame, Engine.SimulationTime));
            Engine.Ticked += (_, now) =>
            {
                foreach (var router in Network.Devices.OfType<Router>())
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

        // Purpose:       A PC pings an address, and the clock ticks until the ping ends.
        // Precondition:  receives device; target.
        // Postcondition: returns the finished ping.
        public PingSession Ping(NetworkDevice device, string target)
        {
            var session = new PingSession(device, ((IIpDevice)device).Ip, IPv4Address.Parse(target), identifier: 1);
            Engine.Ticked += (_, now) => session.OnTick(now);
            session.Start(Engine, Engine.SimulationTime);

            for (int i = 0; i < 2000 && !session.IsFinished; i++)
                Engine.Tick();

            return session;
        }

        // Purpose:       A neighbor of R1 (on R2's cable) tells it one row - a message written by the test.
        // Precondition:  receives network - e.g. "8.8.8.0/24"; metric; source - the sender's address; sourcePort.
        // Postcondition: returns nothing - R1 got the message.
        public void TellR1(string network, int metric, string source = "10.0.12.2", ushort sourcePort = UdpPorts.Rip)
        {
            R2.Ip.SendDirect(R2ToR1, MacAddress.ForMulticast(RipProcess.RipGroup), IPv4Address.Parse(source), RipProcess.RipGroup,
                new UdpDatagram(sourcePort, UdpPorts.Rip, new RipMessage([new RipRow(Prefix(network), metric)])), Engine, ttl: 1);
            Engine.Tick();
            Engine.Tick();   // one tick more than needed - the frame surely arrived
        }
    }

    // Purpose:       Reads a network from text (shorter tests).
    // Precondition:  receives text - e.g. "10.0.0.0/24".
    // Postcondition: returns it (the test fails when the text is not a network).
    private static NetworkPrefix Prefix(string text)
    {
        Assert.True(NetworkPrefix.TryParse(text, out var prefix));
        return prefix;
    }

    // Purpose:       Turns RIP on for every network of a router.
    // Precondition:  receives router.
    // Postcondition: returns nothing.
    private static void EnableEverywhere(Router router)
    {
        foreach (var prefix in router.Interfaces.Select(NetworkPrefix.OfPort).OfType<NetworkPrefix>())
            router.Rip.Enable(prefix);
    }

    // Purpose:       Finds what a router learned about a network.
    // Precondition:  receives router; network.
    // Postcondition: returns the route, or null.
    private static LearnedRoute? Learned(Router router, string network) =>
        router.Rip.Routes.SingleOrDefault(r => r.Prefix == Prefix(network));

    // Every test below: Purpose = its name; Precondition: receives nothing; Postcondition: returns nothing (passes or fails)

    [Fact]
    // Purpose: the step's main check - R1 learns the network behind R3, distance 2, through R2; a ping passes both ways.
    public void Routers_in_a_row_learn_far_networks_and_a_ping_passes_without_static_routes()
    {
        var net = new Chain();
        net.Run(65);   // the news needs at most 30 seconds per router

        var route = Learned(net.R1, "172.16.0.0/24");
        Assert.NotNull(route);
        Assert.Equal(2, route.Metric);
        Assert.Equal(IPv4Address.Parse("10.0.12.2"), route.NextHop);
        Assert.Equal(1, Learned(net.R2, "172.16.0.0/24")!.Metric);    // R2 is next to R3
        Assert.Null(Learned(net.R3, "172.16.0.0/24"));                // R3 is connected to it - nothing to learn

        var ping = net.Ping(net.Pc1, "172.16.0.10");
        Assert.Equal(4, ping.Received);
        Assert.Contains(ping.Lines, l => l.EndsWith("TTL=125"));      // 128 - three routers on the way back
    }

    [Fact]
    // Purpose: RIP is off until it is turned on - nothing is sent and nothing is learned.
    public void RIP_is_off_by_default()
    {
        var net = new Chain(rip: false);
        net.Run(65);

        Assert.Empty(net.Sent);
        Assert.All(new[] { net.R1, net.R2, net.R3 }, r => Assert.Empty(r.Rip.Routes));
    }

    [Fact]
    // Purpose: an update goes out at once and then every 30 seconds, as a UDP 520 datagram to the group, with TTL 1.
    public void An_update_leaves_at_once_and_then_every_30_seconds()
    {
        var net = new Chain(rip: false);
        net.R1.Rip.Enable(Prefix("10.0.12.0/24"));
        net.Run(70);

        var updates = net.Sent.Where(s => s.Device == net.R1).ToList();
        Assert.Equal(3, updates.Count);   // at about 0, 30 and 60 seconds
        Assert.InRange((updates[1].Time - updates[0].Time).TotalSeconds, 29.9, 30.5);   // a tick is 0.4 seconds

        var frame = updates[0].Frame;
        var packet = Assert.IsType<Ipv4Packet>(frame.Payload);
        var datagram = Assert.IsType<UdpDatagram>(packet.Payload);
        Assert.Equal("01:00:5E:00:00:09", frame.Destination.ToString());
        Assert.Equal("224.0.0.9", packet.Destination.ToString());
        Assert.Equal(1, packet.Ttl);
        Assert.Equal(520, datagram.DestinationPort);
        Assert.Equal([new RipRow(Prefix("10.0.12.0/24"), 1)], Assert.IsType<RipMessage>(datagram.Payload).Rows);
    }

    [Fact]
    // Purpose: a network RIP is not turned on for is not told to anyone.
    public void A_network_without_RIP_is_not_told()
    {
        var net = new Chain();
        net.R3.Rip.Disable(Prefix("172.16.0.0/24"));
        net.Run(65);

        Assert.Null(Learned(net.R1, "172.16.0.0/24"));
        Assert.NotNull(Learned(net.R1, "10.0.23.0/24"));   // the others are told as usual
    }

    [Fact]
    // Purpose: the trust order - the same network by S and by R: S is used; without it, R.
    public void A_static_route_beats_a_RIP_route_to_the_same_network()
    {
        var net = new Chain(rip: false);
        net.R1.Rip.Enable(Prefix("10.0.12.0/24"));
        net.TellR1("8.8.8.0/24", 2);
        var s = StaticRoute.Create(IPv4Address.Parse("8.8.8.0"), SubnetMask.FromPrefixLength(24), IPv4Address.Parse("10.0.12.77"));
        net.R1.AddStaticRoute(s);

        var target = IPv4Address.Parse("8.8.8.8");
        Assert.Equal("10.0.12.77", net.R1.Routing.ResolveNextHop(net.R1.Interfaces, target).Address.ToString());
        var lines = net.R1.Routing.GetEntries(net.R1.Interfaces);
        Assert.True(lines.Single(l => l.Kind == RouteKind.Rip).IsOverruled);   // shown as "not used"

        net.R1.RemoveStaticRoute(s);
        Assert.Equal("10.0.12.2", net.R1.Routing.ResolveNextHop(net.R1.Interfaces, target).Address.ToString());
        Assert.False(net.R1.Routing.GetEntries(net.R1.Interfaces).Single(l => l.Kind == RouteKind.Rip).IsOverruled);
    }

    [Fact]
    // Purpose: the most exact mask still comes first - a RIP /24 beats a static /8, although S is more trusted.
    public void A_more_exact_RIP_route_beats_a_wider_static_one()
    {
        var net = new Chain(rip: false);
        net.R1.Rip.Enable(Prefix("10.0.12.0/24"));
        net.TellR1("8.8.8.0/24", 2);
        net.R1.AddStaticRoute(StaticRoute.Create(IPv4Address.Parse("8.0.0.0"), SubnetMask.FromPrefixLength(8), IPv4Address.Parse("10.0.12.77")));

        Assert.Equal("10.0.12.2", net.R1.Routing.ResolveNextHop(net.R1.Interfaces, IPv4Address.Parse("8.8.8.8")).Address.ToString());
    }

    [Fact]
    // Purpose: 15 is learned, 16 is not - and a router that holds 15 tells its neighbors 16.
    public void The_longest_way_is_15()
    {
        var net = new Chain(rip: false);
        net.R1.Rip.Enable(Prefix("10.0.12.0/24"));
        net.TellR1("8.8.15.0/24", 15);
        net.TellR1("8.8.16.0/24", 16);

        Assert.Equal(15, Learned(net.R1, "8.8.15.0/24")!.Metric);
        Assert.Null(Learned(net.R1, "8.8.16.0/24"));

        net.Sent.Clear();
        net.Run(31);
        var told = net.Sent.Where(s => s.Device == net.R1)
            .SelectMany(s => ((RipMessage)((UdpDatagram)((Ipv4Packet)s.Frame.Payload).Payload).Payload).Rows);
        Assert.Contains(new RipRow(Prefix("8.8.15.0/24"), 16), told);
    }

    [Fact]
    // Purpose: which rows replace a line: another neighbor only with a shorter way; the same neighbor always; its 16 removes.
    public void A_line_changes_for_a_shorter_way_or_for_the_same_neighbor()
    {
        var net = new Chain(rip: false);
        net.R1.Rip.Enable(Prefix("10.0.12.0/24"));

        net.TellR1("8.8.8.0/24", 5);
        net.TellR1("8.8.8.0/24", 5, source: "10.0.12.9");    // the same length - the first one stays
        net.TellR1("8.8.8.0/24", 16, source: "10.0.12.9");   // another neighbor can't reach it - not our problem
        Assert.Equal("10.0.12.2", Learned(net.R1, "8.8.8.0/24")!.NextHop.ToString());

        net.TellR1("8.8.8.0/24", 3, source: "10.0.12.9");    // shorter - taken
        Assert.Equal("10.0.12.9", Learned(net.R1, "8.8.8.0/24")!.NextHop.ToString());

        net.TellR1("8.8.8.0/24", 7, source: "10.0.12.9");    // the same neighbor, longer now - believed
        Assert.Equal(7, Learned(net.R1, "8.8.8.0/24")!.Metric);

        net.TellR1("8.8.8.0/24", 16, source: "10.0.12.9");   // the same neighbor lost it - the line is gone
        Assert.Null(Learned(net.R1, "8.8.8.0/24"));
    }

    [Fact]
    // Purpose: messages that must be ignored - a sender outside the port's network, our own address, not from port 520.
    public void Messages_not_from_a_neighbor_router_are_ignored()
    {
        var net = new Chain(rip: false);
        net.R1.Rip.Enable(Prefix("10.0.12.0/24"));

        net.TellR1("8.8.1.0/24", 1, source: "99.0.0.1");
        net.TellR1("8.8.2.0/24", 1, source: "10.0.12.1");
        net.TellR1("8.8.3.0/24", 1, sourcePort: 5000);
        net.TellR1("192.168.1.0/24", 1);   // R1 is connected to this one itself

        Assert.Empty(net.R1.Rip.Routes);
    }

    [Fact]
    // Purpose: turning RIP off in a network forgets what was learned there; turning IP routing off forgets everything and
    //          stops the updates.
    public void Turning_RIP_or_IP_routing_off_forgets_learned_lines()
    {
        var net = new Chain();
        net.Run(65);
        Assert.NotEmpty(net.R1.Rip.Routes);

        net.R1.Rip.Disable(Prefix("10.0.12.0/24"));
        Assert.Empty(net.R1.Rip.Routes);

        Assert.NotEmpty(net.R2.Rip.Routes);
        net.R2.SetIpRouting(false);
        net.Sent.Clear();
        net.Run(31);
        Assert.Empty(net.R2.Rip.Routes);
        Assert.DoesNotContain(net.Sent, s => s.Device == net.R2);
    }

    [Fact]
    // Purpose: the neighbor's port goes off - the learned line waits (not used), and is not told to others.
    public void A_learned_line_with_no_working_port_is_not_used()
    {
        var net = new Chain();
        net.Run(65);
        net.R1ToR2.Disable();

        var line = net.R1.Routing.GetEntries(net.R1.Interfaces).Single(l => l.Network == IPv4Address.Parse("172.16.0.0"));
        Assert.False(line.IsActive);
        Assert.Throws<DomainException>(() => net.R1.Routing.ResolveNextHop(net.R1.Interfaces, IPv4Address.Parse("172.16.0.10")));
    }

    [Fact]
    // Purpose: more than 25 networks go out in more than one message.
    public void A_long_table_is_split_into_messages_of_25_rows()
    {
        var net = new Chain(rip: false);
        net.R1.Rip.Enable(Prefix("10.0.12.0/24"));
        for (var i = 0; i < 30; i++)
            net.TellR1($"8.8.{i}.0/24", 1);
        Assert.Equal(30, net.R1.Rip.Routes.Count);

        net.Run(1);
        net.Sent.Clear();
        net.Run(30);
        var sizes = net.Sent.Where(s => s.Device == net.R1)
            .Select(s => ((RipMessage)((UdpDatagram)((Ipv4Packet)s.Frame.Payload).Payload).Payload).Rows.Count);
        Assert.Equal([25, 6], sizes);   // 30 learned + 1 of its own
    }

    [Fact]
    // Purpose: a PC on the cable does not take a RIP message, and a ping to the group address is not answered.
    public void Only_RIP_routers_take_group_messages()
    {
        var net = new Chain();
        var accepted = new List<string>();
        net.Engine.FrameAccepted += (_, e) => accepted.Add(e.Device.Name);
        net.Run(5);

        Assert.Contains("R2", accepted);
        Assert.DoesNotContain("PC1", accepted);
        Assert.Equal(0, net.Ping(net.Pc1, "224.0.0.9").Received);
    }

    [Fact]
    // Purpose: the ticked networks are saved; learned lines are not; a damaged part is skipped.
    public void RIP_networks_are_saved_and_learned_lines_are_not()
    {
        var net = new Chain();
        net.Run(65);

        var snapshot = NetworkSnapshotWriter.ToSnapshot(net.Network, new Dictionary<EntityId, (double X, double Y)>());
        var loaded = (Router)NetworkSnapshotReader.FromSnapshot(snapshot).GetDevice(net.R1.Id)!;
        Assert.Equal(net.R1.Rip.EnabledNetworks, loaded.Rip.EnabledNetworks);
        Assert.Empty(loaded.Rip.Routes);

        loaded.Rip.LoadSettingsText("10.0.0.0/24;rubbish;10.0.0.5/24;10.1.0.0/99;10.2.0.0/16");
        Assert.Equal([Prefix("10.0.0.0/24"), Prefix("10.2.0.0/16")], loaded.Rip.EnabledNetworks);
    }
}
