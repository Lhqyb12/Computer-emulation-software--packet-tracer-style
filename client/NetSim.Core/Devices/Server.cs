using NetSim.Core.Common;       // EntityId
using NetSim.Core.Common.Exceptions;   // DomainException (step 25)
using NetSim.Core.Dns;          // DnsServer, DnsRecord (step 24)
using NetSim.Core.Simulation;   // UdpPorts (step 24)
using NetSim.Core.Tcp;          // TcpPorts (step 25)
using NetSim.Core.Web;          // WebServer, WebPage (step 25)

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// A server - an end device that gives services to the others.
// Step 24: its first real service - a DNS SERVER (the "contacts list" of the network: name -> address).
// Step 25: its second service - a WEB SERVER (pages, on TCP port 80).
// ": EndDevice" = it is an end device (it pings, gets an address from DHCP, asks DNS, opens pages - like a PC)
public class Server : EndDevice
{
    // Purpose: Builds a new Server with a new id.
    // Input:   name - the device name.
    // Output:  none (a constructor). Passes the name and DeviceType.Server on to EndDevice
    public Server(string name)
        : base(name, DeviceType.Server)
    {
        DnsServer = BuildDnsServer();   // step 24
        WebServer = BuildWebServer();   // step 25
    }

    // Purpose: Builds a Server with a saved id - only for loading a saved network.
    // Input:   id - the saved id; name - the device name.
    // Output:  none (a constructor).
    internal Server(EntityId id, string name)
        : base(id, name, DeviceType.Server)
    {
        DnsServer = BuildDnsServer();   // step 24
        WebServer = BuildWebServer();   // step 25
    }

    // Purpose:       Says what a server does in a network (step 12 - its own answer to NetworkDevice's abstract question).
    // Precondition:  receives nothing.
    // Postcondition: returns the server's sentence, shown under its name in the Device Properties panel.
    public override string RoleDescription =>
        "Server - an end device that gives services to the others, such as web pages, addresses (DHCP) and names (DNS).";

    // ----- DNS server (step 24) -----

    // The server's DNS server - its records (saved with the project) answer "what is the address of this name?"
    public DnsServer DnsServer { get; }

    // ----- Web server (step 25) -----

    // The server's web server - its pages (saved with the project) are sent to browsers that connect to port 80
    public WebServer WebServer { get; }

    // The names of the settings in the saved settings "bag": the records, e.g. "grades.school>192.168.10.50>300";
    // (step 25) the pages' paths, e.g. "/;/grades" - and one more key per page, "WebPage /grades" = its text (a text
    // may hold any character, so it gets a key of its own instead of being joined with others)
    private const string DnsRecordsKey = "DnsRecords";
    private const string WebPagesKey = "WebPages";
    private const string WebPageKeyPrefix = "WebPage ";

    // Purpose:       Builds the DNS server and lets it listen on UDP port 53 (both constructors call it).
    // Precondition:  receives nothing. Ip is already built (by EndDevice).
    // Postcondition: returns the DNS server (no records yet).
    private DnsServer BuildDnsServer()
    {
        var server = new DnsServer(Ip);
        Ip.ListenOnUdp(UdpPorts.Dns, server);
        return server;
    }

    // Purpose:       Step 25 - builds the web server and lets it wait for calls on TCP port 80 (both constructors call it).
    // Precondition:  receives nothing. Ip is already built (by EndDevice).
    // Postcondition: returns the web server (with its "/" page).
    private WebServer BuildWebServer()
    {
        var server = new WebServer();
        Ip.Tcp.Listen(TcpPorts.Http, server);
        return server;
    }

    // Purpose:       Writes the server's settings into the save: an end device's (DHCP ports, DNS servers), its DNS
    //                records, and (step 25) its web pages.
    // Precondition:  receives settings - the device's settings "bag", not null.
    // Postcondition: returns nothing - the bag also has "DnsRecords", "WebPages" and one "WebPage <path>" per page.
    // "override" + "base.SaveSettings" = EndDevice's settings first, then its own
    protected internal override void SaveSettings(IDictionary<string, string> settings)
    {
        base.SaveSettings(settings);
        settings[DnsRecordsKey] = string.Join(";", DnsServer.Records.Select(r => r.ToSettingsText()));

        // Step 25: the paths (a path has no ";"), and each page's text under its own key
        var pages = WebServer.Pages;
        settings[WebPagesKey] = string.Join(";", pages.Select(p => p.Path));
        foreach (var page in pages)
            settings[WebPageKeyPrefix + page.Path] = page.Text;
    }

    // Purpose:       Reads the server's settings back: an end device's, its DNS records, then (step 25) its web pages.
    // Precondition:  receives settings - the device's settings "bag", not null (may be empty).
    // Postcondition: returns nothing - the records and pages are the saved ones (a damaged one is skipped). A project
    //                saved before step 25 has no "WebPages" - then the server keeps its "/" page.
    protected internal override void LoadSettings(IReadOnlyDictionary<string, string> settings)
    {
        base.LoadSettings(settings);

        settings.TryGetValue(DnsRecordsKey, out var text);
        var records = new List<DnsRecord>();
        foreach (var part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (DnsRecord.TryParseSettingsText(part, out var record))
                records.Add(record!);
        }

        DnsServer.ReplaceRecords(records);

        // Step 25: the pages - each path, and its text from its own key
        if (!settings.TryGetValue(WebPagesKey, out var paths))
            return;

        var pages = new List<WebPage>();
        foreach (var path in paths.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!settings.TryGetValue(WebPageKeyPrefix + path, out var pageText))
                continue;   // the text is missing - skip it

            try
            {
                pages.Add(WebPage.Create(path, pageText));
            }
            catch (DomainException)
            {
                // a damaged save - skip it
            }
        }

        WebServer.ReplacePages(pages);
    }
}
