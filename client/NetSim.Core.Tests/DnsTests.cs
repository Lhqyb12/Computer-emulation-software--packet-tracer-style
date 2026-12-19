using NetSim.Core.Common;              // EntityId
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // DeviceType, NetworkDevice, EndDevice, Server, Router, Switch
using NetSim.Core.Dhcp;                // DhcpPool
using NetSim.Core.Dns;                 // DnsRecord, DnsName, DnsLookup, DnsLookupState, DnsMessage
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address, SubnetMask
using NetSim.Core.Persistence;         // NetworkSnapshotWriter, NetworkSnapshotReader
using NetSim.Core.Simulation;          // SimulationEngine, PingSession, EthernetFrame, Ipv4Packet, UdpDatagram
using NetSim.Core.Topology;            // Network
using static NetSim.Core.Tests.TestNetwork;   // Add, Cable, SetIp - the shared helpers

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 24: tests of DNS - a PC asks its DNS server for a name's address (a query and an answer on UDP 53), remembers
// the answer in its DNS cache for the time the server gave (and asks nothing meanwhile), "does not exist" is answered
// and not remembered, no DNS server / no answer fail with a reason, ping works by name, DHCP hands out the DNS server,
// the server may be in another network, and the records and typed DNS servers are saved.
// Like the other test files, the engine runs without its clock thread: the tests call Tick() themselves - and, like the
// simulation service, every tick also ticks the PCs' DHCP and DNS clients.
public class DnsTests
{
    // One switch, a PC and a Server (the DNS server) in 192.168.10.0/24:
    //
    //   PC1 192.168.10.11 (DNS server 192.168.10.50) ─┐
    //                                                  ├─ SW1
    //   SRV 192.168.10.50 (grades.school -> .50,     ─┘
    //                      printer.school -> .5)
    private sealed class Lan
    {
        public Network Network { get; } = new("Test");
        public SimulationEngine Engine { get; } = new(action => action());   // "run it at once" - no UI thread in a test
        public Switch Sw { get; }
        public EndDevice Pc1 { get; }
        public Server Srv { get; }
        public NetworkInterface Pc1Port { get; }
        public NetworkInterface SrvPort { get; }

        // Every frame put on a cable
        public List<EthernetFrame> Sent { get; } = [];

        // Purpose:       Builds the network and makes every tick tick the DHCP and DNS clients too.
        // Precondition:  receives nothing.
        // Postcondition: returns nothing (a constructor).
        public Lan()
        {
            Sw = (Switch)Add(Network, DeviceType.Switch, "SW1");
            Pc1 = (EndDevice)Add(Network, DeviceType.Pc, "PC1");
            Srv = (Server)Add(Network, DeviceType.Server, "SRV");

            (Pc1Port, _) = Cable(Network, Pc1, Sw);
            (SrvPort, _) = Cable(Network, Srv, Sw);
            SetIp(Pc1Port, "192.168.10.11/24");
            SetIp(SrvPort, "192.168.10.50/24");
            Pc1.Dns.SetTypedServer(Pc1Port, IPv4Address.Parse("192.168.10.50"));

            Srv.DnsServer.AddRecord(Record("grades.school", "192.168.10.50"));
            Srv.DnsServer.AddRecord(Record("printer.school", "192.168.10.5"));

            // Like SimulationService.OnTicked: every tick also ticks every end device's DHCP and DNS clients
            Engine.Ticked += (_, now) =>
            {
                foreach (var device in Network.Devices.OfType<EndDevice>())
                {
                    device.Dhcp.OnTick(now, Engine);
                    device.Dns.OnTick(now);
                }
            };
            Engine.FrameSent += (_, e) => Sent.Add(e.Frame);
        }

        // Purpose:       A device looks a name up, and the clock ticks until the lookup is done (at most 100 ticks).
        // Precondition:  receives device; name.
        // Postcondition: returns the finished lookup.
        public DnsLookup LookUp(EndDevice device, string name)
        {
            var lookup = device.Dns.BeginLookup(DnsName.Normalize(name), device.Interfaces, Engine.SimulationTime, Engine);
            for (int i = 0; i < 100 && !lookup.IsDone; i++)
                Engine.Tick();
            return lookup;
        }

        // Purpose:       Ticks the clock a number of times.
        // Precondition:  receives ticks.
        // Postcondition: returns nothing.
        public void Run(int ticks)
        {
            for (int i = 0; i < ticks; i++)
                Engine.Tick();
        }

        // Purpose:       How many DNS messages went on a cable so far.
        // Precondition:  receives nothing.
        // Postcondition: returns the count.
        public int DnsMessagesSent() =>
            Sent.Count(f => (f.Payload as Ipv4Packet)?.Payload is UdpDatagram { Payload: DnsMessage });
    }

    // Purpose:       Builds a record from text values (shorter tests).
    // Precondition:  receives name; address; seconds - "remember for" (300 by default).
    // Postcondition: returns the checked record.
    private static DnsRecord Record(string name, string address, int seconds = 300) =>
        DnsRecord.Create(name, IPv4Address.Parse(address), TimeSpan.FromSeconds(seconds));

    // ----- Asking -----

    [Fact]
    // Purpose:       Test - a PC asks its DNS server and gets the name's address; the answer is remembered.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_PC_finds_the_address_of_a_name()
    {
        var lan = new Lan();

        var lookup = lan.LookUp(lan.Pc1, "printer.school");

        Assert.Equal(DnsLookupState.Found, lookup.State);
        Assert.Equal(IPv4Address.Parse("192.168.10.5"), lookup.Address);
        Assert.False(lookup.FromCache);
        Assert.Single(lan.Pc1.Dns.GetCache(lan.Engine.SimulationTime), e => e.Name == "printer.school");
    }

    [Fact]
    // Purpose:       Test - the second time, the answer comes from the DNS cache: not one DNS message is sent.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_second_time_nothing_is_sent()
    {
        var lan = new Lan();
        lan.LookUp(lan.Pc1, "grades.school");
        var before = lan.DnsMessagesSent();

        var second = lan.LookUp(lan.Pc1, "grades.school");

        Assert.True(second.FromCache);
        Assert.Equal(before, lan.DnsMessagesSent());   // nothing more went on a cable
    }

    [Fact]
    // Purpose:       Test - upper and lower case are the same name.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Upper_and_lower_case_are_the_same_name()
    {
        var lan = new Lan();

        var lookup = lan.LookUp(lan.Pc1, "Grades.School");

        Assert.Equal(IPv4Address.Parse("192.168.10.50"), lookup.Address);
    }

    [Fact]
    // Purpose:       Test - a name with no record: the server answers "does not exist", and it is not remembered.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_name_that_does_not_exist_is_answered_and_not_remembered()
    {
        var lan = new Lan();

        var lookup = lan.LookUp(lan.Pc1, "nosuch.school");

        Assert.Equal(DnsLookupState.NotFound, lookup.State);
        Assert.Empty(lan.Pc1.Dns.GetCache(lan.Engine.SimulationTime));
    }

    [Fact]
    // Purpose:       Test - an answer is forgotten when its "remember for" ends; then the server is asked again.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_remembered_answer_is_forgotten_after_its_time()
    {
        var lan = new Lan();
        lan.Srv.DnsServer.AddRecord(Record("short.school", "192.168.10.60", seconds: 10));
        lan.LookUp(lan.Pc1, "short.school");

        lan.Run(30);   // 12 seconds - more than 10

        Assert.Empty(lan.Pc1.Dns.GetCache(lan.Engine.SimulationTime));
        Assert.False(lan.LookUp(lan.Pc1, "short.school").FromCache);   // asked again
    }

    // ----- What fails -----

    [Fact]
    // Purpose:       Test - with no DNS server set, the lookup fails at once with the reason.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void No_DNS_server_set_fails_with_the_reason()
    {
        var lan = new Lan();
        lan.Pc1.Dns.SetTypedServer(lan.Pc1Port, null);

        var lookup = lan.LookUp(lan.Pc1, "grades.school");

        Assert.Equal(DnsLookupState.Failed, lookup.State);
        Assert.Contains("No DNS server is set", lookup.Problem);
    }

    [Fact]
    // Purpose:       Test - a DNS server that does not answer (its cable is out): the lookup fails after 10 seconds.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_server_that_does_not_answer_times_out()
    {
        var lan = new Lan();
        lan.Network.RemoveConnection(lan.SrvPort.Connection!);

        var lookup = lan.LookUp(lan.Pc1, "grades.school");

        Assert.Equal(DnsLookupState.Failed, lookup.State);
        Assert.Equal("The DNS server 192.168.10.50 did not answer.", lookup.Problem);
    }

    // ----- Ping by name -----

    [Fact]
    // Purpose:       Test - a ping by name: the name is looked up first, then the ping goes to its address.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Ping_works_by_name()
    {
        var lan = new Lan();
        var lookup = lan.Pc1.Dns.BeginLookup("grades.school", lan.Pc1.Interfaces, lan.Engine.SimulationTime, lan.Engine);
        var ping = new PingSession(lan.Pc1, lan.Pc1.Ip, lookup, identifier: 1, count: 2);
        lan.Engine.Ticked += (_, now) => ping.OnTick(now);

        ping.Start(lan.Engine, lan.Engine.SimulationTime);
        for (int i = 0; i < 300 && !ping.IsFinished; i++)
            lan.Engine.Tick();

        Assert.Equal(2, ping.Received);
        Assert.Contains("Pinging grades.school [192.168.10.50]:", ping.Lines);
        Assert.Equal("grades.school", ping.TargetText);
    }

    [Fact]
    // Purpose:       Test - a ping to a name that does not exist: one line, like Windows, and no summary.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Ping_to_an_unknown_name_says_it_could_not_find_it()
    {
        var lan = new Lan();
        var lookup = lan.Pc1.Dns.BeginLookup("nosuch.school", lan.Pc1.Interfaces, lan.Engine.SimulationTime, lan.Engine);
        var ping = new PingSession(lan.Pc1, lan.Pc1.Ip, lookup, identifier: 1, count: 2);
        lan.Engine.Ticked += (_, now) => ping.OnTick(now);

        ping.Start(lan.Engine, lan.Engine.SimulationTime);
        for (int i = 0; i < 100 && !ping.IsFinished; i++)
            lan.Engine.Tick();

        Assert.Equal(0, ping.Sent);
        Assert.Contains("Ping request could not find host nosuch.school. Please check the name and try again.", ping.Lines);
        Assert.DoesNotContain(ping.Lines, l => l.StartsWith("Packets:"));
    }

    // ----- Where the DNS server comes from / where it is -----

    [Fact]
    // Purpose:       Test - a PC set to DHCP gets the DNS server from the pool, and can look names up with it.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void DHCP_hands_out_the_DNS_server()
    {
        var lan = new Lan();
        var r1 = (Router)Add(lan.Network, DeviceType.Router, "R1");
        var (routerPort, _) = Cable(lan.Network, r1, lan.Sw);
        SetIp(routerPort, "192.168.10.1/24");
        r1.DhcpServer.AddPool(DhcpPool.Create("Room10", IPv4Address.Parse("192.168.10.0"), SubnetMask.FromPrefixLength(24),
            IPv4Address.Parse("192.168.10.1"), IPv4Address.Parse("192.168.10.50"),
            IPv4Address.Parse("192.168.10.1"), IPv4Address.Parse("192.168.10.99"), TimeSpan.FromDays(1)));

        var pc2 = (EndDevice)Add(lan.Network, DeviceType.Pc, "PC2");
        var (pc2Port, _) = Cable(lan.Network, pc2, lan.Sw);
        pc2.Dhcp.Enable(pc2Port).Start(lan.Engine.SimulationTime, lan.Engine);
        lan.Run(20);

        Assert.Equal(IPv4Address.Parse("192.168.10.50"), pc2.Dns.ServerOf(pc2Port));
        Assert.Equal(IPv4Address.Parse("192.168.10.5"), lan.LookUp(pc2, "printer.school").Address);
    }

    [Fact]
    // Purpose:       Test - the DNS server may be in another network: the query is an ordinary letter through the router.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_DNS_server_may_be_in_another_network()
    {
        var lan = new Lan();
        lan.Srv.Interfaces.First(p => p.MacAddress is not null).SetIPv4DefaultGateway(IPv4Address.Parse("192.168.10.1"));
        var r1 = (Router)Add(lan.Network, DeviceType.Router, "R1");
        var (lanPort, _) = Cable(lan.Network, r1, lan.Sw);
        SetIp(lanPort, "192.168.10.1/24");
        var pc4 = (EndDevice)Add(lan.Network, DeviceType.Pc, "PC4");
        var (farPort, pc4Port) = Cable(lan.Network, r1, pc4, crossover: true);
        SetIp(farPort, "10.0.0.1/24");
        SetIp(pc4Port, "10.0.0.5/24", gateway: "10.0.0.1");
        pc4.Dns.SetTypedServer(pc4Port, IPv4Address.Parse("192.168.10.50"));

        var lookup = lan.LookUp(pc4, "grades.school");

        Assert.Equal(IPv4Address.Parse("192.168.10.50"), lookup.Address);
    }

    // ----- Rules and saving -----

    [Fact]
    // Purpose:       Test - bad names and records are refused; a second record for a name too.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Bad_names_and_records_are_refused()
    {
        var lan = new Lan();

        Assert.False(DnsName.TryNormalize("bad name", out _));          // a space
        Assert.False(DnsName.TryNormalize("-bad.school", out _));       // starts with "-"
        Assert.False(DnsName.TryNormalize("a..school", out _));         // an empty part
        Assert.False(DnsName.TryNormalize("10.0.0.5", out _));          // an address, not a name
        Assert.Throws<DomainException>(() => Record("ok.school", "0.0.0.0"));               // not one device
        Assert.Throws<DomainException>(() => Record("ok.school", "192.168.10.7", seconds: 5));   // too short
        Assert.Throws<DomainException>(() => lan.Srv.DnsServer.AddRecord(Record("GRADES.school", "192.168.10.8")));   // twice
    }

    [Fact]
    // Purpose:       Test - a Server's records and a PC's typed DNS server are saved with the project.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Records_and_typed_DNS_servers_are_saved()
    {
        var lan = new Lan();

        var snapshot = NetworkSnapshotWriter.ToSnapshot(lan.Network, new Dictionary<EntityId, (double X, double Y)>());
        var loaded = NetworkSnapshotReader.FromSnapshot(snapshot);
        var srv = (Server)loaded.GetDevice(lan.Srv.Id)!;
        var pc1 = (EndDevice)loaded.GetDevice(lan.Pc1.Id)!;

        Assert.Equal(["grades.school", "printer.school"], srv.DnsServer.Records.Select(r => r.Name));
        Assert.Equal(IPv4Address.Parse("192.168.10.50"), pc1.Dns.ServerOf(pc1.Interfaces.First(p => p.MacAddress is not null)));
    }
}
