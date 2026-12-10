using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // DeviceType, NetworkDevice, IIpDevice
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, MacAddress
using NetSim.Core.Simulation;          // SimulationEngine, PingSession, IpHandler, Ipv4Packet, IcmpEchoMessage
using NetSim.Core.Topology;            // Network
using static NetSim.Core.Tests.TestNetwork;   // Add, Cable, SetIp - the shared helpers

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: tests of ping - a PC pings another one in its network (ARP first, the letter waits for the answer), the
// answer comes back with the time and the TTL, a missing answer is a timeout, a router answers pings to its own ports but
// does not route yet, and pinging the device's own address never touches a cable.
// Like the other test files, the engine runs without its clock thread: the tests call Tick() themselves.
public class PingTests
{
    // The network of most tests (the same as in ArpTests):
    //
    //   PC1 192.168.1.10 ─┐
    //   PC2 192.168.1.20 ─┼─ SW1 ── R1 (G0/0 192.168.1.1)   R1 (G0/1 10.0.0.1) ── PC4 10.0.0.5
    //   PC3 192.168.1.30 ─┘
    private sealed class Lan
    {
        public Network Network { get; } = new("Test");
        public SimulationEngine Engine { get; } = new(action => action());   // "run it at once" - no UI thread in a test
        public NetworkDevice Pc1 { get; }
        public NetworkDevice Pc2 { get; }
        public NetworkDevice Router { get; }
        public NetworkInterface Pc1Port { get; }
        public NetworkInterface Pc2Port { get; }

        // Every frame that went on a cable (the payload's protocol: "ARP" / "ICMP"), and every drop with its reason
        public List<string> SentProtocols { get; } = [];
        public List<(string Device, string? Reason)> Dropped { get; } = [];

        // Purpose:       Builds the network and starts recording.
        // Precondition:  receives nothing.
        // Postcondition: returns nothing (a constructor).
        public Lan()
        {
            var sw = Add(Network, DeviceType.Switch, "SW1");
            Pc1 = Add(Network, DeviceType.Pc, "PC1");
            Pc2 = Add(Network, DeviceType.Pc, "PC2");
            var pc3 = Add(Network, DeviceType.Pc, "PC3");
            Router = Add(Network, DeviceType.Router, "R1");
            var pc4 = Add(Network, DeviceType.Pc, "PC4");

            (Pc1Port, _) = Cable(Network, Pc1, sw);
            (Pc2Port, _) = Cable(Network, Pc2, sw);
            var (pc3Port, _) = Cable(Network, pc3, sw);
            var (routerLanPort, _) = Cable(Network, Router, sw);
            var (routerFarPort, pc4Port) = Cable(Network, Router, pc4, crossover: true);

            SetIp(Pc1Port, "192.168.1.10/24", gateway: "192.168.1.1");
            SetIp(Pc2Port, "192.168.1.20/24", gateway: "192.168.1.1");
            SetIp(pc3Port, "192.168.1.30/24", gateway: "192.168.1.1");
            SetIp(routerLanPort, "192.168.1.1/24");
            SetIp(routerFarPort, "10.0.0.1/24");
            SetIp(pc4Port, "10.0.0.5/24", gateway: "10.0.0.1");

            Engine.FrameSent += (_, e) => SentProtocols.Add(e.Frame.Payload.Protocol);
            Engine.FrameDropped += (_, e) => Dropped.Add((e.Device.Name, e.Reason));
        }

        // Purpose:       A device pings an address, and the clock ticks (sessions get every tick, like the service does)
        //                until the ping ends.
        // Precondition:  receives device - a device that sends IP packets; target - e.g. "192.168.1.20"; count - attempts.
        // Postcondition: returns the finished ping.
        public PingSession Ping(NetworkDevice device, string target, int count = PingSession.DefaultCount)
        {
            var session = new PingSession(device, Ip(device), IPv4Address.Parse(target), identifier: 1, count);
            Engine.Ticked += (_, now) => session.OnTick(now);
            session.Start(Engine, Engine.SimulationTime);

            // 1,000 ticks = 400 seconds of simulation time - far more than 4 timeouts of 10 seconds
            for (int i = 0; i < 1000 && !session.IsFinished; i++)
                Engine.Tick();

            return session;
        }

        // Purpose:       A device's IP code. "(IIpDevice)" = we know it is a device that sends IP packets.
        // Precondition:  receives device.
        // Postcondition: returns its IpHandler.
        public static IpHandler Ip(NetworkDevice device) => ((IIpDevice)device).Ip;
    }

    // ----- A ping that is answered -----

    [Fact]
    // Purpose:       Test - a ping in the same network: all 4 attempts are answered - even the first, which waited for ARP.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_ping_in_the_same_network_gets_four_replies()
    {
        var lan = new Lan();

        var ping = lan.Ping(lan.Pc1, "192.168.1.20");

        Assert.Equal(4, ping.Sent);
        Assert.Equal(4, ping.Received);
        Assert.Equal("Pinging 192.168.1.20:", ping.Lines[0]);
        Assert.Equal(4, ping.Lines.Count(l => l.StartsWith("Reply from 192.168.1.20:")));
        Assert.Contains("Packets: Sent = 4, Received = 4, Lost = 0 (0% loss)", ping.Lines);
    }

    [Fact]
    // Purpose:       Test - the round trip PC - switch - PC and back is 4 cables x 0.4 s = 1600 ms, and the answer of a PC
    //                arrives with TTL 128 (no router on the way).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_reply_shows_the_round_trip_time_and_the_TTL()
    {
        var lan = new Lan();

        var ping = lan.Ping(lan.Pc1, "192.168.1.20");

        // The 2nd attempt does not wait for ARP any more - exactly 4 cables
        Assert.Contains("Reply from 192.168.1.20: seq=2 time=1600ms TTL=128", ping.Lines);
    }

    [Fact]
    // Purpose:       Test - ARP is asked only once: PC1 asks about PC2, and PC2 learned PC1 from the question - so 4 pings
    //                need exactly 2 ARP messages (question + answer) and 8 ICMP messages (4 requests + 4 replies).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void ARP_is_asked_only_once()
    {
        var lan = new Lan();

        lan.Ping(lan.Pc1, "192.168.1.20");

        // Counted every time a frame goes on a cable. ARP: PC1's question (1) + the switch floods it out of its 3 other
        // ports (3) + PC2's answer (1) + the switch passes it to PC1 (1) = 6 - ONE question and ONE answer.
        // ICMP: 4 requests + 4 replies, 2 cables each (the switch knows both PCs by then) = 16
        Assert.Equal(6, lan.SentProtocols.Count(p => p == "ARP"));
        Assert.Equal(16, lan.SentProtocols.Count(p => p == "ICMP"));
        Assert.Equal(0, LanIp(lan.Pc1).WaitingCount);   // nothing is left waiting
    }

    [Fact]
    // Purpose:       Test - a router answers a ping to its own port (the PCs' default gateway), with TTL 255.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_router_answers_a_ping_to_its_own_port()
    {
        var lan = new Lan();

        var ping = lan.Ping(lan.Pc1, "192.168.1.1");

        Assert.Equal(4, ping.Received);
        Assert.Contains(ping.Lines, l => l.StartsWith("Reply from 192.168.1.1:") && l.EndsWith("TTL=255"));
    }

    [Fact]
    // Purpose:       Test - pinging the device's own address is answered at once, inside the device - nothing goes on a
    //                cable.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Pinging_its_own_address_never_touches_a_cable()
    {
        var lan = new Lan();

        var ping = lan.Ping(lan.Pc1, "192.168.1.10");

        Assert.True(ping.IsFinished);
        Assert.Equal(4, ping.Received);
        Assert.Contains("Reply from 192.168.1.10: seq=1 time<1ms TTL=128", ping.Lines);
        Assert.Empty(lan.SentProtocols);
    }

    // ----- A ping that is not answered -----

    [Fact]
    // Purpose:       Test - an address nobody has: every attempt times out, 100% loss.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void An_address_nobody_has_times_out()
    {
        var lan = new Lan();

        var ping = lan.Ping(lan.Pc1, "192.168.1.99");

        Assert.Equal(0, ping.Received);
        Assert.Equal(4, ping.Lines.Count(l => l == "Request timed out."));
        Assert.Contains("Packets: Sent = 4, Received = 0, Lost = 4 (100% loss)", ping.Lines);
    }

    [Fact]
    // Purpose:       Test - the target's cable is unplugged: no answer, so the attempts time out.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void An_unplugged_target_times_out()
    {
        var lan = new Lan();
        lan.Network.RemoveConnection(lan.Pc2Port.Connection!);   // PC2 has no cable now

        var ping = lan.Ping(lan.Pc1, "192.168.1.20", count: 2);

        Assert.Equal(0, ping.Received);
        Assert.Equal(2, ping.Lines.Count(l => l == "Request timed out."));
    }

    [Fact]
    // Purpose:       Test - another network: the letter goes to the default gateway, but the router does not route yet
    //                (step 21) - it drops it with that reason, and the attempts time out.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Another_network_is_not_routed_yet()
    {
        var lan = new Lan();

        var ping = lan.Ping(lan.Pc1, "10.0.0.5", count: 1);

        Assert.Equal(0, ping.Received);
        Assert.Contains(lan.Dropped, d => d.Device == "R1" && d.Reason!.Contains("step 21"));
    }

    [Fact]
    // Purpose:       Test - a PC that receives a letter for another IP address (but its own MAC address) drops it.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_PC_drops_a_letter_for_another_IP_address()
    {
        var lan = new Lan();
        var packet = new Ipv4Packet(IPv4Address.Parse("192.168.1.10"), IPv4Address.Parse("192.168.1.77"), 128,
            IcmpEchoMessage.CreateRequest(identifier: 1, sequenceNumber: 1));

        lan.Engine.Send(lan.Pc1Port, new EthernetFrame(lan.Pc1Port.MacAddress!.Value, lan.Pc2Port.MacAddress!.Value, packet));
        lan.Engine.Tick();   // to the switch (it floods - PC2 is not learned yet)
        lan.Engine.Tick();   // to PC2, PC3 and R1

        Assert.Contains(lan.Dropped, d => d.Device == "PC2" && d.Reason!.Contains("192.168.1.77"));
    }

    // ----- What can't be done -----

    [Fact]
    // Purpose:       Test - another network and no default gateway: the ping does not even start.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Another_network_without_a_gateway_is_refused()
    {
        var lan = new Lan();
        lan.Pc2Port.SetIPv4DefaultGateway(null);

        var error = Assert.Throws<DomainException>(() => lan.Ping(lan.Pc2, "10.0.0.5"));
        Assert.Contains("no default gateway", error.Message);
    }

    // ----- The waiting letters -----

    [Fact]
    // Purpose:       Test - several letters for the same unknown address wait together, and only ONE ARP question goes out.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Waiting_letters_share_one_ARP_question()
    {
        var lan = new Lan();
        var ip = Lan.Ip(lan.Pc1);
        var target = IPv4Address.Parse("192.168.1.20");

        var first = ip.Send(lan.Pc1.Interfaces, target, IcmpEchoMessage.CreateRequest(1, 1), lan.Engine.SimulationTime, lan.Engine);
        var second = ip.Send(lan.Pc1.Interfaces, target, IcmpEchoMessage.CreateRequest(1, 2), lan.Engine.SimulationTime, lan.Engine);

        Assert.Equal(IpSendResult.WaitingForArp, first);
        Assert.Equal(IpSendResult.WaitingForArp, second);
        Assert.Equal(2, ip.WaitingCount);
        Assert.Single(lan.SentProtocols, p => p == "ARP");   // one question so far
    }

    [Fact]
    // Purpose:       Test - a full waiting queue forgets its oldest letter.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_full_waiting_queue_forgets_its_oldest_letter()
    {
        var lan = new Lan();
        var ip = Lan.Ip(lan.Pc1);
        var target = IPv4Address.Parse("192.168.1.99");   // nobody answers - the letters keep waiting

        for (ushort i = 1; i <= IpHandler.MaxWaitingPackets + 5; i++)
            ip.Send(lan.Pc1.Interfaces, target, IcmpEchoMessage.CreateRequest(1, i), lan.Engine.SimulationTime, lan.Engine);

        Assert.Equal(IpHandler.MaxWaitingPackets, ip.WaitingCount);
    }

    [Fact]
    // Purpose:       Test - the engine raises Ticked after every tick, even when no frame moves (a ping needs it for its
    //                timeouts).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_engine_ticks_even_when_nothing_moves()
    {
        var engine = new SimulationEngine(action => action());
        var ticks = new List<TimeSpan>();
        engine.Ticked += (_, now) => ticks.Add(now);

        engine.Tick();
        engine.Tick();

        Assert.Equal([TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(800)], ticks);
    }

    // Purpose:       A device's IP code.
    // Precondition:  receives device - a device that sends IP packets.
    // Postcondition: returns its IpHandler.
    private static IpHandler LanIp(NetworkDevice device) => Lan.Ip(device);
}
