using NetSim.Core.Common;       // EntityId
using NetSim.Core.Dns;          // DnsServer, DnsRecord (step 24)
using NetSim.Core.Simulation;   // UdpPorts (step 24)

namespace NetSim.Core.Devices;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// A server - an end device that gives services to the others.
// Step 24: its first real service - a DNS SERVER (the "contacts list" of the network: name -> address).
// ": EndDevice" = it is an end device (it pings, gets an address from DHCP, asks DNS - like a PC)
public class Server : EndDevice
{
    // Purpose: Builds a new Server with a new id.
    // Input:   name - the device name.
    // Output:  none (a constructor). Passes the name and DeviceType.Server on to EndDevice
    public Server(string name)
        : base(name, DeviceType.Server)
    {
        DnsServer = BuildDnsServer();   // step 24
    }

    // Purpose: Builds a Server with a saved id - only for loading a saved network.
    // Input:   id - the saved id; name - the device name.
    // Output:  none (a constructor).
    internal Server(EntityId id, string name)
        : base(id, name, DeviceType.Server)
    {
        DnsServer = BuildDnsServer();   // step 24
    }

    // Purpose:       Says what a server does in a network (step 12 - its own answer to NetworkDevice's abstract question).
    // Precondition:  receives nothing.
    // Postcondition: returns the server's sentence, shown under its name in the Device Properties panel.
    public override string RoleDescription =>
        "Server - an end device that gives services to the others, such as web pages, addresses (DHCP) and names (DNS).";

    // ----- DNS server (step 24) -----

    // The server's DNS server - its records (saved with the project) answer "what is the address of this name?"
    public DnsServer DnsServer { get; }

    // The name of the setting in the saved settings "bag": the records, e.g. "grades.school>192.168.10.50>300"
    private const string DnsRecordsKey = "DnsRecords";

    // Purpose:       Builds the DNS server and lets it listen on UDP port 53 (both constructors call it).
    // Precondition:  receives nothing. Ip is already built (by EndDevice).
    // Postcondition: returns the DNS server (no records yet).
    private DnsServer BuildDnsServer()
    {
        var server = new DnsServer(Ip);
        Ip.ListenOnUdp(UdpPorts.Dns, server);
        return server;
    }

    // Purpose:       Writes the server's settings into the save: an end device's (DHCP ports, DNS servers) and its
    //                DNS records.
    // Precondition:  receives settings - the device's settings "bag", not null.
    // Postcondition: returns nothing - the bag also has "DnsRecords" = the records, separated by ";".
    // "override" + "base.SaveSettings" = EndDevice's settings first, then its own
    protected internal override void SaveSettings(IDictionary<string, string> settings)
    {
        base.SaveSettings(settings);
        settings[DnsRecordsKey] = string.Join(";", DnsServer.Records.Select(r => r.ToSettingsText()));
    }

    // Purpose:       Reads the server's settings back: an end device's, then its DNS records.
    // Precondition:  receives settings - the device's settings "bag", not null (may be empty).
    // Postcondition: returns nothing - the records are the saved ones (a damaged one is skipped).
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
    }
}
