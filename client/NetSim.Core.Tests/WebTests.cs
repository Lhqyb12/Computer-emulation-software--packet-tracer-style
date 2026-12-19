using NetSim.Core.Common;              // EntityId
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // DeviceType, NetworkDevice, EndDevice, Server, Router, Switch
using NetSim.Core.Dns;                 // DnsRecord
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address
using NetSim.Core.Persistence;         // NetworkSnapshotWriter, NetworkSnapshotReader
using NetSim.Core.Simulation;          // SimulationEngine, EthernetFrame, Ipv4Packet
using NetSim.Core.Tcp;                 // TcpSegment, TcpState
using NetSim.Core.Topology;            // Network
using NetSim.Core.Web;                 // WebPage, WebServer, WebBrowser
using static NetSim.Core.Tests.TestNetwork;   // Add, Cable, SetIp - the shared helpers

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25: tests of TCP and the web server - the three-way handshake, a page in one part and in several (numbered, in
// order), 404, RST for a port nobody listens on, a name through DNS, a lost segment sent again (and a copy not taken
// twice), a cut cable that fails after 3 tries, a server in another network, the closing order (FIN, TimeWait), and the
// pages saved with the project.
// Like the other test files, the engine runs without its clock thread: the tests call Tick() themselves - and, like the
// simulation service, every tick also ticks the DHCP / DNS clients, the TCP connections and the browsers.
public class WebTests
{
    // One switch, a PC and a Server in 192.168.10.0/24:
    //
    //   PC1 192.168.10.11 (DNS server 192.168.10.50) ─┐
    //                                                  ├─ SW1
    //   SRV 192.168.10.50 (web server, DNS server:    ─┘
    //                      grades.school -> .50)
    private sealed class Lan
    {
        public Network Network { get; } = new("Test");
        public SimulationEngine Engine { get; } = new(action => action());   // "run it at once" - no UI thread in a test
        public Switch Sw { get; }
        public EndDevice Pc1 { get; }
        public Server Srv { get; }
        public NetworkInterface Pc1Port { get; }
        public NetworkInterface SrvPort { get; }

        // Every frame put on a cable, with the device that put it there
        public List<(NetworkDevice Device, EthernetFrame Frame)> Sent { get; } = [];

        // Purpose:       Builds the network and makes every tick tick the clients, connections and browsers too.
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
            Srv.DnsServer.AddRecord(DnsRecord.Create("grades.school", IPv4Address.Parse("192.168.10.50"), TimeSpan.FromMinutes(5)));

            // Like SimulationService.OnTicked
            Engine.Ticked += (_, now) =>
            {
                foreach (var device in Network.Devices.OfType<EndDevice>())
                {
                    device.Dhcp.OnTick(now, Engine);
                    device.Dns.OnTick(now);
                    device.Ip.Tcp.OnTick(now, Engine);
                    device.Browser.OnTick(now, Engine);
                }
            };
            Engine.FrameSent += (_, e) => Sent.Add((e.Device, e.Frame));
        }

        // Purpose:       A device opens an address, and the clock ticks until the browser is done (at most 500 ticks).
        // Precondition:  receives device; address.
        // Postcondition: returns the device's browser.
        public WebBrowser Open(EndDevice device, string address)
        {
            device.Browser.Browse(address, device.Interfaces, Engine.SimulationTime, Engine);
            for (int i = 0; i < 500 && device.Browser.IsBusy; i++)
                Engine.Tick();
            return device.Browser;
        }

        // Purpose:       Ticks the clock a number of times.
        // Precondition:  receives ticks.
        // Postcondition: returns nothing.
        public void Run(int ticks)
        {
            for (int i = 0; i < ticks; i++)
                Engine.Tick();
        }

        // Purpose:       The TCP segments that went on a cable so far, in order (each counted once per cable it crossed).
        // Precondition:  receives nothing.
        // Postcondition: returns the segments, with the IP packet around each.
        public List<(Ipv4Packet Packet, TcpSegment Segment)> Segments() =>
            Sent.Select(s => s.Frame.Payload as Ipv4Packet)
                .Where(p => p?.Payload is TcpSegment)
                .Select(p => (p!, (TcpSegment)p!.Payload))
                .ToList();

        // Purpose:       The segments one device SENT itself (each one once - not again when the switch passes it on).
        // Precondition:  receives from - the sender's address.
        // Postcondition: returns them in order.
        public List<TcpSegment> SegmentsFrom(string from) =>
            Sent.Where(s => s.Device is not Switch)                       // put on the cable by the device itself
                .Select(s => s.Frame.Payload as Ipv4Packet)
                .Where(p => p?.Payload is TcpSegment && p.Source == IPv4Address.Parse(from))
                .Select(p => (TcpSegment)p!.Payload)
                .ToList();
    }

    // ----- Opening, data and closing -----

    [Fact]
    // Purpose:       Test - the connection opens with the three-way handshake: SYN, SYN-ACK, ACK, with matching numbers.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_connection_opens_with_the_three_way_handshake()
    {
        var lan = new Lan();

        lan.Open(lan.Pc1, "http://192.168.10.50/");

        var pc = lan.SegmentsFrom("192.168.10.11");
        var srv = lan.SegmentsFrom("192.168.10.50");
        Assert.True(pc[0].IsSyn && !pc[0].IsAck);                                    // 1. SYN
        Assert.True(srv[0].IsSyn && srv[0].IsAck);                                   // 2. SYN-ACK
        Assert.Equal(pc[0].SequenceNumber + 1, srv[0].AcknowledgmentNumber);         //    "your SYN arrived"
        Assert.True(pc[1].IsAck && !pc[1].IsSyn && pc[1].Data.Length == 0);         // 3. ACK
        Assert.Equal(srv[0].SequenceNumber + 1, pc[1].AcknowledgmentNumber);         //    "your SYN arrived"
        Assert.Equal(80, srv[0].SourcePort);
    }

    [Fact]
    // Purpose:       Test - the "/" page arrives whole (200 OK) and the connection closes.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_page_arrives_whole()
    {
        var lan = new Lan();

        var browser = lan.Open(lan.Pc1, "http://192.168.10.50/");

        Assert.Equal(200, browser.StatusCode);
        Assert.Equal(WebServer.WelcomeText, browser.PageText);
        Assert.Equal("Connection closed.", browser.Lines[^1]);
    }

    [Fact]
    // Purpose:       Test - a long page is cut into parts of at most 200 characters, numbered by characters, and put
    //                together in order.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_long_page_arrives_in_numbered_parts()
    {
        var lan = new Lan();
        var text = string.Concat(Enumerable.Range(1, 90).Select(i => $"Line{i:00}"));   // 90 x 6 = 540 characters
        lan.Srv.WebServer.AddPage(WebPage.Create("/long", text));

        var browser = lan.Open(lan.Pc1, "http://192.168.10.50/long");

        Assert.Equal(text, browser.PageText);
        var parts = lan.SegmentsFrom("192.168.10.50").Where(s => s.Data.Length > 0).ToList();
        Assert.True(parts.Count >= 3);
        Assert.All(parts, p => Assert.True(p.Data.Length <= TcpSegment.MaxData));
        for (int i = 1; i < parts.Count; i++)
            Assert.Equal(parts[i - 1].SequenceNumber + (uint)parts[i - 1].Data.Length, parts[i].SequenceNumber);
    }

    [Fact]
    // Purpose:       Test - a page the server does not have: 404 Not Found.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_missing_page_is_404()
    {
        var lan = new Lan();

        var browser = lan.Open(lan.Pc1, "http://192.168.10.50/teachers");

        Assert.Equal(404, browser.StatusCode);
        Assert.Contains(browser.Lines, l => l.StartsWith("404 Not Found", StringComparison.Ordinal));
    }

    [Fact]
    // Purpose:       Test - the server says FIN first, the PC answers ACK and FIN, and the server waits in TimeWait, then
    //                forgets the connection.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_server_closes_first_and_waits_in_TimeWait()
    {
        var lan = new Lan();
        lan.Open(lan.Pc1, "http://192.168.10.50/");

        var fins = lan.Segments().Where(s => s.Segment.IsFin).Select(s => s.Packet.Source.ToString()).Distinct().ToList();
        Assert.Equal(["192.168.10.50", "192.168.10.11"], fins);                     // the server first
        Assert.Equal(TcpState.TimeWait, Assert.Single(lan.Srv.Ip.Tcp.Connections).State);
        Assert.Empty(lan.Pc1.Ip.Tcp.Connections);

        lan.Run(30);   // 12 seconds - more than 10

        Assert.Empty(lan.Srv.Ip.Tcp.Connections);
    }

    // ----- What fails -----

    [Fact]
    // Purpose:       Test - a device where nothing listens on port 80 answers RST: "Connection refused" at once.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Nobody_on_port_80_answers_RST()
    {
        var lan = new Lan();
        var pc2 = (EndDevice)Add(lan.Network, DeviceType.Pc, "PC2");
        var (pc2Port, _) = Cable(lan.Network, pc2, lan.Sw);
        SetIp(pc2Port, "192.168.10.12/24");

        var browser = lan.Open(lan.Pc1, "http://192.168.10.12/");

        Assert.Contains(lan.Segments(), s => s.Segment.IsRst);
        Assert.StartsWith("Failed: Connection refused", browser.Lines[^1], StringComparison.Ordinal);
        Assert.Null(browser.StatusCode);
    }

    [Fact]
    // Purpose:       Test - a cable cut after the connection opened: the request is sent 3 times, then it fails.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_cut_cable_fails_after_three_tries()
    {
        var lan = new Lan();
        lan.Pc1.Browser.Browse("http://192.168.10.50/", lan.Pc1.Interfaces, lan.Engine.SimulationTime, lan.Engine);

        // Tick until the handshake ended, then cut the server's cable
        for (int i = 0; i < 50 && !lan.Pc1.Browser.Lines.Any(l => l.StartsWith("Connected", StringComparison.Ordinal)); i++)
            lan.Engine.Tick();
        lan.Network.RemoveConnection(lan.SrvPort.Connection!);
        for (int i = 0; i < 500 && lan.Pc1.Browser.IsBusy; i++)
            lan.Engine.Tick();

        Assert.Equal("Failed: 192.168.10.50 did not answer - gave up after 3 tries.", lan.Pc1.Browser.Lines[^1]);
        Assert.Contains("2 of our segments had to be sent again (no ACK in 3 seconds).", lan.Pc1.Browser.Lines);
    }

    [Fact]
    // Purpose:       Test - lost segments are sent again: the server's first data part (and the ACK of the request)
    //                disappear from the cables; both sides send again, the page still arrives whole, and the request
    //                that arrived twice is answered once.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_lost_segment_is_sent_again_and_a_copy_is_not_taken_twice()
    {
        var lan = new Lan();
        var lose = false;
        var lost = false;
        lan.Engine.FrameSent += (_, e) =>
        {
            if (!lost && (e.Frame.Payload as Ipv4Packet)?.Payload is TcpSegment { Data.Length: > 0 } s && s.SourcePort == 80)
                lose = true;   // the server's first data part is on the cable
        };
        lan.Engine.Ticked += (_, _) =>
        {
            if (lose && !lost)
            {
                lan.Engine.Clear();   // every frame on the cables right now is lost
                lost = true;
            }
        };

        var browser = lan.Open(lan.Pc1, "http://192.168.10.50/");

        Assert.True(lost);
        Assert.Equal(200, browser.StatusCode);
        Assert.Equal(WebServer.WelcomeText, browser.PageText);
        Assert.Equal(1, lan.Srv.WebServer.RequestsAnswered);
        var firstPart = lan.SegmentsFrom("192.168.10.50").First(s => s.Data.Length > 0);
        Assert.True(lan.Segments().Count(s => s.Segment.SourcePort == 80 && s.Segment.Data.Length > 0 &&
                                              s.Segment.SequenceNumber == firstPart.SequenceNumber) >= 3);   // sent again
    }

    // ----- Names, other networks -----

    [Fact]
    // Purpose:       Test - an address with a name: DNS first, then the connection.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_name_is_looked_up_with_DNS_first()
    {
        var lan = new Lan();
        lan.Srv.WebServer.AddPage(WebPage.Create("/grades", "Math 95"));

        var browser = lan.Open(lan.Pc1, "http://Grades.School/grades");

        Assert.Equal("Math 95", browser.PageText);
        Assert.Contains("grades.school is 192.168.10.50 (answered by DNS server 192.168.10.50).", browser.Lines);
        Assert.Equal("http://grades.school/grades", browser.Address);
    }

    [Fact]
    // Purpose:       Test - a name that does not exist: the browser stops after DNS, nothing is sent over TCP.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void An_unknown_name_stops_after_DNS()
    {
        var lan = new Lan();

        var browser = lan.Open(lan.Pc1, "http://nosuch.school/");

        Assert.Equal("Failed: nosuch.school does not exist (DNS).", browser.Lines[^1]);
        Assert.Empty(lan.Segments());
    }

    [Fact]
    // Purpose:       Test - the web server may be in another network: the segments are ordinary letters through a router.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_web_server_may_be_in_another_network()
    {
        var lan = new Lan();
        lan.SrvPort.SetIPv4DefaultGateway(IPv4Address.Parse("192.168.10.1"));
        var r1 = (Router)Add(lan.Network, DeviceType.Router, "R1");
        var (lanPort, _) = Cable(lan.Network, r1, lan.Sw);
        SetIp(lanPort, "192.168.10.1/24");
        var pc4 = (EndDevice)Add(lan.Network, DeviceType.Pc, "PC4");
        var (farPort, pc4Port) = Cable(lan.Network, r1, pc4, crossover: true);
        SetIp(farPort, "10.0.0.1/24");
        SetIp(pc4Port, "10.0.0.5/24", gateway: "10.0.0.1");

        var browser = lan.Open(pc4, "http://192.168.10.50/");

        Assert.Equal(200, browser.StatusCode);
    }

    // ----- Rules and saving -----

    [Fact]
    // Purpose:       Test - typed addresses: the forms that work, and the ones refused with a reason.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Addresses_are_read_and_bad_ones_refused()
    {
        Assert.True(WebBrowser.TryParseAddress("grades.school", out var host, out var path, out _));
        Assert.Equal(("grades.school", "/"), (host, path));
        Assert.True(WebBrowser.TryParseAddress("HTTP://192.168.10.50/a/b.txt", out host, out path, out _));
        Assert.Equal(("192.168.10.50", "/a/b.txt"), (host, path));

        Assert.False(WebBrowser.TryParseAddress("https://grades.school/", out _, out _, out _));      // no encryption
        Assert.False(WebBrowser.TryParseAddress("grades.school:8080/", out _, out _, out _));        // no port
        Assert.False(WebBrowser.TryParseAddress("http:///grades", out _, out _, out _));             // no server
        Assert.False(WebBrowser.TryParseAddress("grades.school/a b", out _, out _, out _));          // a space
    }

    [Fact]
    // Purpose:       Test - bad pages are refused; a second page for a path too.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Bad_pages_are_refused()
    {
        var server = new WebServer();

        Assert.Throws<DomainException>(() => WebPage.Create("grades", "x"));                  // no "/"
        Assert.Throws<DomainException>(() => WebPage.Create("/a b", "x"));                    // a space
        Assert.Throws<DomainException>(() => WebPage.Create("/ok", "  "));                    // no text
        Assert.Throws<DomainException>(() => WebPage.Create("/ok", new string('x', 2001)));   // too long
        Assert.Throws<DomainException>(() => server.AddPage(WebPage.Create("/", "again")));   // twice
    }

    [Fact]
    // Purpose:       Test - a Server's pages are saved with the project (any characters in the text).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Pages_are_saved()
    {
        var lan = new Lan();
        lan.Srv.WebServer.AddPage(WebPage.Create("/grades", "Math; 95 > 90 | ok\r\nשלום"));

        var snapshot = NetworkSnapshotWriter.ToSnapshot(lan.Network, new Dictionary<EntityId, (double X, double Y)>());
        var loaded = NetworkSnapshotReader.FromSnapshot(snapshot);
        var srv = (Server)loaded.GetDevice(lan.Srv.Id)!;

        Assert.Equal(["/", "/grades"], srv.WebServer.Pages.Select(p => p.Path));
        Assert.Equal("Math; 95 > 90 | ok\r\nשלום", srv.WebServer.Pages[1].Text);
    }
}
