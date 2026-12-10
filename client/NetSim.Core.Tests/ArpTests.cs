using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // DeviceType, NetworkDevice, IArpDevice
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, MacAddress
using NetSim.Core.Simulation;          // SimulationEngine, ArpRequestPlan, ArpCache
using NetSim.Core.Topology;            // Network
using static NetSim.Core.Tests.TestNetwork;   // Add, Cable, SetIp - the shared helpers

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 19: tests of ARP - a device finds the MAC address of an IP address by asking everyone, only the owner answers
// (to the asker only), both remember each other, a known address is not asked again, another network means asking about
// the default gateway, and the router answers for its own ports but never lets the question out of its network.
// Like the other test files, the engine runs without its clock thread: the tests call Tick() themselves.
public class ArpTests
{
    // The network of most tests:
    //
    //   PC1 192.168.1.10 ─┐
    //   PC2 192.168.1.20 ─┼─ SW1 ── R1 (G0/0 192.168.1.1)   R1 (G0/1 10.0.0.1) ── PC4 10.0.0.5
    //   PC3 192.168.1.30 ─┘
    //
    // Two networks: 192.168.1.0/24 (the PCs' default gateway is R1's 192.168.1.1) and 10.0.0.0/24
    private sealed class Lan
    {
        public Network Network { get; } = new("Test");
        public SimulationEngine Engine { get; } = new(action => action());   // "run it at once" - no UI thread in a test
        public NetworkDevice Pc1 { get; }
        public NetworkDevice Pc2 { get; }
        public NetworkDevice Pc3 { get; }
        public NetworkDevice Router { get; }
        public NetworkDevice Pc4 { get; }
        public NetworkInterface Pc2Port { get; }         // PC2's own port
        public NetworkInterface RouterLanPort { get; }   // R1's port in 192.168.1.0/24
        public NetworkInterface Pc4Port { get; }         // PC4's own port

        // Who took / dropped frames (device names), and why they dropped them - filled by the engine's events
        public List<string> Accepted { get; } = [];
        public List<(string Device, string? Reason)> Dropped { get; } = [];

        // Purpose:       Builds the network and starts recording.
        // Precondition:  receives nothing.
        // Postcondition: returns nothing (a constructor).
        public Lan()
        {
            var sw = Add(Network, DeviceType.Switch, "SW1");
            Pc1 = Add(Network, DeviceType.Pc, "PC1");
            Pc2 = Add(Network, DeviceType.Pc, "PC2");
            Pc3 = Add(Network, DeviceType.Pc, "PC3");
            Router = Add(Network, DeviceType.Router, "R1");
            Pc4 = Add(Network, DeviceType.Pc, "PC4");

            var (pc1Port, _) = Cable(Network, Pc1, sw);
            (Pc2Port, _) = Cable(Network, Pc2, sw);
            var (pc3Port, _) = Cable(Network, Pc3, sw);
            (RouterLanPort, _) = Cable(Network, Router, sw);                         // router - switch: straight
            var (routerFarPort, pc4Port) = Cable(Network, Router, Pc4, crossover: true);   // router - PC: crossover
            Pc4Port = pc4Port;

            SetIp(pc1Port, "192.168.1.10/24", gateway: "192.168.1.1");
            SetIp(Pc2Port, "192.168.1.20/24", gateway: "192.168.1.1");
            SetIp(pc3Port, "192.168.1.30/24", gateway: "192.168.1.1");
            SetIp(RouterLanPort, "192.168.1.1/24");
            SetIp(routerFarPort, "10.0.0.1/24");
            SetIp(Pc4Port, "10.0.0.5/24", gateway: "10.0.0.1");

            Engine.FrameAccepted += (_, e) => Accepted.Add(e.Device.Name);
            Engine.FrameDropped += (_, e) => Dropped.Add((e.Device.Name, e.Reason));
        }

        // Purpose:       A device looks for the MAC address of an IP address: it decides, sends the question if needed, and
        //                the ticks run until everything it caused has happened.
        // Precondition:  receives device - a device that speaks IP; targetIp - e.g. "192.168.1.20".
        // Postcondition: returns the plan ArpHandler.Start made.
        public ArpRequestPlan Ask(NetworkDevice device, string targetIp)
        {
            var plan = Arp(device).Start(device.Interfaces, IPv4Address.Parse(targetIp), Engine.SimulationTime);

            if (plan.Request is not null)
                Engine.Send(plan.Port, plan.Request);

            for (int i = 0; i < 200 && Engine.FramesInTransit > 0; i++)
                Engine.Tick();

            return plan;
        }

        // Purpose:       Finds what a device's ARP table says about an IP address, right now.
        // Precondition:  receives device - a device that speaks IP; ip - e.g. "192.168.1.20".
        // Postcondition: returns the MAC address, or null when the table does not know it.
        public MacAddress? Known(NetworkDevice device, string ip) =>
            Arp(device).Cache.Lookup(IPv4Address.Parse(ip), Engine.SimulationTime)?.MacAddress;

        // Purpose:       A device's ARP code. "(IArpDevice)" = we know it is a device that speaks IP.
        // Precondition:  receives device.
        // Postcondition: returns its ArpHandler.
        public static ArpHandler Arp(NetworkDevice device) => ((IArpDevice)device).Arp;
    }

    // ----- The question and the answer -----

    [Fact]
    // Purpose:       Test - only the owner of the address answers, and the asker learns its MAC address.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Only_the_owner_answers_and_the_asker_learns_its_MAC_address()
    {
        var lan = new Lan();

        lan.Ask(lan.Pc1, "192.168.1.20");

        Assert.Equal(lan.Pc2Port.MacAddress, lan.Known(lan.Pc1, "192.168.1.20"));   // PC1 knows PC2's MAC address now
        Assert.Equal(["PC2", "PC1"], lan.Accepted);                                   // PC2 took the question, PC1 the answer
        Assert.Contains(lan.Dropped, d => d.Device == "PC3" && d.Reason!.Contains("192.168.1.20"));   // PC3: not about me
        Assert.Contains(lan.Dropped, d => d.Device == "R1" && d.Reason!.Contains("192.168.1.20"));    // the router too
    }

    [Fact]
    // Purpose:       Test - the question reaches everyone, but the answer goes to the asker ONLY (the switch learned
    //                where PC1 is from the question - step 18).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_answer_goes_only_to_the_asker()
    {
        var lan = new Lan();

        lan.Ask(lan.Pc1, "192.168.1.20");

        // PC3 heard ONE frame (the question to everyone) - not the answer
        Assert.Single(lan.Dropped, d => d.Device == "PC3");
        Assert.Single(lan.Dropped, d => d.Device == "R1");
    }

    [Fact]
    // Purpose:       Test - the owner also remembers the asker (so it will not have to ask back).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_owner_remembers_the_asker_too()
    {
        var lan = new Lan();

        lan.Ask(lan.Pc1, "192.168.1.20");

        Assert.NotNull(lan.Known(lan.Pc2, "192.168.1.10"));   // PC2 learned PC1 from the question
        Assert.Null(lan.Known(lan.Pc3, "192.168.1.10"));      // PC3 did not - the question was not about it
    }

    [Fact]
    // Purpose:       Test - nobody answers for an address nobody has; the asker learns nothing.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Nobody_answers_for_an_address_nobody_has()
    {
        var lan = new Lan();

        lan.Ask(lan.Pc1, "192.168.1.99");

        Assert.Empty(lan.Accepted);                                     // no question taken, no answer
        Assert.Equal(0, LanArpCount(lan.Pc1));                         // PC1 learned nothing
        Assert.Equal(3, lan.Dropped.Count);                             // PC2, PC3 and R1 all ignored it
    }

    [Fact]
    // Purpose:       Test - an address already in the ARP table is not asked about again.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_known_address_is_not_asked_again()
    {
        var lan = new Lan();
        lan.Ask(lan.Pc1, "192.168.1.20");

        var second = lan.Ask(lan.Pc1, "192.168.1.20");

        Assert.NotNull(second.Known);    // found in the table...
        Assert.Null(second.Request);     // ...so nothing was sent
    }

    // ----- Another network, and the router -----

    [Fact]
    // Purpose:       Test - an address in ANOTHER network: the question is about the default gateway (the router) - and
    //                the router answers for its port.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Another_network_means_asking_about_the_default_gateway()
    {
        var lan = new Lan();

        var plan = lan.Ask(lan.Pc1, "10.0.0.5");

        Assert.True(plan.ViaGateway);
        Assert.Equal(IPv4Address.Parse("192.168.1.1"), plan.AskedIp);
        Assert.Equal(lan.RouterLanPort.MacAddress, lan.Known(lan.Pc1, "192.168.1.1"));   // the router's port answered
    }

    [Fact]
    // Purpose:       Test - the router never lets an ARP question out of its own network: PC4 (in the other network)
    //                hears nothing.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_router_keeps_ARP_in_its_own_network()
    {
        var lan = new Lan();

        lan.Ask(lan.Pc1, "192.168.1.1");   // a question the router takes (it is about its port)
        lan.Ask(lan.Pc1, "10.0.0.5");      // ...and one it knows the answer to - still nothing goes to PC4

        Assert.DoesNotContain("PC4", lan.Accepted);
        Assert.DoesNotContain(lan.Dropped, d => d.Device == "PC4");
    }

    [Fact]
    // Purpose:       Test - a router asks too (out of the port in the target's network).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_router_can_ask_as_well()
    {
        var lan = new Lan();

        lan.Ask(lan.Router, "10.0.0.5");

        Assert.Equal(lan.Pc4Port.MacAddress, lan.Known(lan.Router, "10.0.0.5"));
    }

    // ----- What can't be done -----

    [Fact]
    // Purpose:       Test - another network and no default gateway: refused with a clear reason.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Another_network_without_a_gateway_is_refused()
    {
        var lan = new Lan();
        lan.Pc2Port.SetIPv4DefaultGateway(null);   // PC2 keeps its address, but has NO gateway now

        var error = Assert.Throws<DomainException>(() => lan.Ask(lan.Pc2, "10.0.0.5"));
        Assert.Contains("no default gateway", error.Message);
    }

    [Fact]
    // Purpose:       Test - a device can't ask about its own address, nor ask without any IP address.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Its_own_address_or_no_address_is_refused()
    {
        var lan = new Lan();
        var lonely = Add(lan.Network, DeviceType.Pc, "PC9");   // a PC with no cable and no address

        Assert.Throws<DomainException>(() => lan.Ask(lan.Pc1, "192.168.1.10"));   // its own
        Assert.Throws<DomainException>(() => lan.Ask(lonely, "192.168.1.20"));     // no connected port with an IP
    }

    // ----- Forgetting -----

    [Fact]
    // Purpose:       Test - an ARP line is forgotten after the aging time (simulation time - 400 ms a tick).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void An_old_line_is_forgotten()
    {
        var lan = new Lan();
        Lan.Arp(lan.Pc1).Cache.AgingTime = TimeSpan.FromSeconds(1);   // remember for 1 second only
        lan.Ask(lan.Pc1, "192.168.1.20");
        Assert.NotNull(lan.Known(lan.Pc1, "192.168.1.20"));

        lan.Engine.Tick();   // +0.4 s
        lan.Engine.Tick();   // +0.8 s
        lan.Engine.Tick();   // +1.2 s - older than 1 second now

        Assert.Null(lan.Known(lan.Pc1, "192.168.1.20"));
    }

    [Fact]
    // Purpose:       Test - a full table makes room by forgetting its OLDEST line.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_full_table_forgets_its_oldest_line()
    {
        var lan = new Lan();
        var cache = new ArpCache(capacity: 2, agingTime: TimeSpan.FromMinutes(5));
        var mac = MacAddress.Parse("00:00:00:00:00:01");

        cache.Learn(IPv4Address.Parse("192.168.1.101"), mac, lan.Pc2Port, TimeSpan.FromSeconds(1));
        cache.Learn(IPv4Address.Parse("192.168.1.102"), mac, lan.Pc2Port, TimeSpan.FromSeconds(2));
        cache.Learn(IPv4Address.Parse("192.168.1.103"), mac, lan.Pc2Port, TimeSpan.FromSeconds(3));   // no room

        Assert.Equal(2, cache.Count);
        Assert.Null(cache.Lookup(IPv4Address.Parse("192.168.1.101"), TimeSpan.FromSeconds(3)));      // the oldest went
        Assert.NotNull(cache.Lookup(IPv4Address.Parse("192.168.1.103"), TimeSpan.FromSeconds(3)));   // the new one is in
    }

    // Purpose:       How many lines a device's ARP table has.
    // Precondition:  receives device - a device that speaks IP.
    // Postcondition: returns the number of lines.
    private static int LanArpCount(NetworkDevice device) => Lan.Arp(device).Cache.Count;
}
