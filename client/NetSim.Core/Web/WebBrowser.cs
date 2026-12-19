using System.Text;                     // StringBuilder
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Dns;                 // DnsResolver, DnsLookup, DnsLookupState, DnsName
using NetSim.Core.Networking;          // NetworkInterface, IPv4Address
using NetSim.Core.Simulation;          // IpHandler, IFrameSender
using NetSim.Core.Tcp;                 // ITcpApplication, TcpConnection, TcpPorts, TcpState

namespace NetSim.Core.Web;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25: the WEB BROWSER of a PC, laptop or server - opens ONE page at a time (decision 7), and writes every step:
//   1. DNS - a name is turned into an address first (step 24; an IP address skips this).
//   2. TCP - a connection to port 80: SYN, SYN-ACK, ACK.
//   3. HTTP - "GET /path" is sent; the response arrives in parts (each acknowledged).
//   4. The server says FIN -> the page is complete; the browser says FIN too -> closed.
// THREADS: used only on the thread that owns the network (the UI thread).
// ": ITcpApplication" = it is a program that talks over TCP connections. "sealed" = no other class can be built on it
public sealed class WebBrowser : ITcpApplication
{
    private readonly IpHandler _ip;                 // the device's IP code (and its TCP code inside it)
    private readonly DnsResolver _dns;              // the device's DNS client - turns a name into an address
    private readonly List<string> _lines = [];      // what was written so far
    private readonly StringBuilder _received = new();   // the response's characters so far

    private IEnumerable<NetworkInterface> _ports = [];   // the device's ports (given by Browse)
    private string _host = string.Empty;            // the name or address that was typed
    private string _path = "/";                     // the page that was asked for
    private DnsLookup? _lookup;                     // the DNS question while it waits, or null
    private TcpConnection? _connection;             // the connection of the current page, or null

    // Purpose:       Builds the browser of one device.
    // Precondition:  receives ip - the device's IP code; dns - its DNS client.
    // Postcondition: returns nothing (a constructor) - nothing opened yet.
    public WebBrowser(IpHandler ip, DnsResolver dns)
    {
        ArgumentNullException.ThrowIfNull(ip);   // null is not allowed
        ArgumentNullException.ThrowIfNull(dns);
        _ip = ip;
        _dns = dns;
    }

    // What was written so far, line by line
    public IReadOnlyList<string> Lines => _lines;

    // The page's text once it arrived (also the explanation of a 404), or null
    public string? PageText { get; private set; }

    // The response's number (200, 404, ...) once it arrived, or null
    public int? StatusCode { get; private set; }

    // true from Browse until the connection ended (one page at a time)
    public bool IsBusy { get; private set; }

    // The address as it is shown, e.g. "http://grades.school/grades" (empty before the first page)
    public string Address { get; private set; } = string.Empty;

    // Purpose:       Splits a typed address into the server part and the page part.
    // Precondition:  receives text - e.g. "http://grades.school/grades", "grades.school", "192.168.10.50/"; host, path,
    //                error - "out" boxes.
    // Postcondition: returns true when it is valid (host = an IP address or a name in lower case; path = "/" when none
    //                was typed); otherwise false and error says why.
    public static bool TryParseAddress(string? text, out string host, out string path, out string? error)
    {
        host = string.Empty;
        path = "/";
        error = null;

        var rest = (text ?? string.Empty).Trim();
        if (rest.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            error = "Only http:// - this simulator's web server does not encrypt (https).";
            return false;
        }

        if (rest.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            rest = rest["http://".Length..];

        // The server part ends at the first "/"; the rest is the page
        var slash = rest.IndexOf('/');
        var hostText = slash < 0 ? rest : rest[..slash];
        if (slash >= 0)
            path = rest[slash..];

        if (hostText.Length == 0)
        {
            error = "Type the server's name or address, e.g. http://grades.school/ or http://192.168.10.50/.";
            return false;
        }

        if (hostText.Contains(':'))
        {
            error = "Type the address without a port - web servers listen on port 80.";
            return false;
        }

        if (IPv4Address.TryParse(hostText, out _))
            host = hostText;
        else if (DnsName.TryNormalize(hostText, out var name))
            host = name;
        else
        {
            error = $"\"{hostText}\" is not an IP address or a valid name.";
            return false;
        }

        if (!WebPage.IsValidPath(path))
        {
            error = $"\"{path}\" is not a valid page path - use letters, digits, \"-\", \"_\", \".\" and \"/\".";
            return false;
        }

        return true;
    }

    // Purpose:       Opens a page: forgets the last one, then DNS (for a name) and the connection.
    // Precondition:  receives address - as typed; ports - the device's ports; now; sender.
    // Postcondition: returns nothing - it started (Lines show how it goes; the page arrives later). Throws
    //                DomainException when the address is not valid or a page is still opening.
    public void Browse(string? address, IEnumerable<NetworkInterface> ports, TimeSpan now, IFrameSender sender)
    {
        ArgumentNullException.ThrowIfNull(ports);   // null is not allowed
        ArgumentNullException.ThrowIfNull(sender);

        if (IsBusy)
            throw new DomainException("A page is still opening - wait for it to end.");

        if (!TryParseAddress(address, out var host, out var path, out var error))
            throw new DomainException(error!);

        // A fresh start
        _lines.Clear();
        _received.Clear();
        PageText = null;
        StatusCode = null;
        _connection = null;
        _lookup = null;
        _ports = ports.ToList();
        _host = host;
        _path = path;
        Address = $"http://{host}{path}";
        IsBusy = true;
        _lines.Add($"Opening {Address}");

        // An IP address -> connect at once; a name -> DNS first (it may already be in the DNS cache)
        if (IPv4Address.TryParse(host, out var ip))
        {
            Connect(ip, now, sender);
            return;
        }

        _lookup = _dns.BeginLookup(host, _ports, now, sender);
        if (_lookup.IsDone)
            AfterLookup(now, sender);
        else
            _lines.Add($"Looking up {host} (DNS)...");
    }

    // Purpose:       One tick of the clock: when the DNS answer came, go on to the connection.
    // Precondition:  receives now; sender.
    // Postcondition: returns nothing.
    public void OnTick(TimeSpan now, IFrameSender sender)
    {
        if (_lookup is { IsDone: true })
            AfterLookup(now, sender);
    }

    // Purpose:       Stops the current page without a word on the cables (another project was opened).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - not busy; later news of the old connection is ignored.
    public void Cancel()
    {
        _lookup = null;
        _connection = null;
        IsBusy = false;
    }

    // ----- ITcpApplication: what the connection tells it -----

    // Purpose:       The handshake ended - send the request.
    // Precondition:  receives connection; now; sender.
    // Postcondition: returns nothing.
    public void OnConnected(TcpConnection connection, TimeSpan now, IFrameSender sender)
    {
        if (connection != _connection)
            return;   // an old connection - not the current page

        _lines.Add("Connected - the three-way handshake is done (SYN, SYN-ACK, ACK).");
        connection.Send(HttpText.Request(_host, _path), now, sender);
        _lines.Add($"Sent: GET {_path} HTTP/1.1");
    }

    // Purpose:       A part of the response arrived.
    // Precondition:  receives connection; data; now; sender (not used).
    // Postcondition: returns nothing - the part is kept and written as a line.
    public void OnDataReceived(TcpConnection connection, string data, TimeSpan now, IFrameSender sender)
    {
        if (connection != _connection)
            return;

        _received.Append(data);
        _lines.Add($"Received part {connection.SegmentsReceived} ({data.Length} characters) - ACK sent.");
    }

    // Purpose:       The server finished sending (FIN) - the response is complete: read it, and close our side.
    // Precondition:  receives connection; now; sender.
    // Postcondition: returns nothing - PageText / StatusCode are set; our FIN is on its way.
    public void OnPeerFinished(TcpConnection connection, TimeSpan now, IFrameSender sender)
    {
        if (connection != _connection)
            return;

        _lines.Add("The server finished sending (FIN) - closing our side too (FIN).");

        if (HttpText.TryParseResponse(_received.ToString(), out var code, out var reason, out var body))
        {
            StatusCode = code;
            PageText = body;
            _lines.Add($"{code} {reason} - {connection.SegmentsReceived} parts, {connection.CharactersReceived} characters.");
        }
        else
        {
            _lines.Add("The server's answer is not an HTTP response.");
        }

        connection.Close(now, sender);
    }

    // Purpose:       The connection ended - properly, or failed (refused / no answer).
    // Precondition:  receives connection.
    // Postcondition: returns nothing - not busy any more.
    public void OnEnded(TcpConnection connection)
    {
        if (connection != _connection)
            return;

        if (connection.Retransmissions > 0)
            _lines.Add($"{connection.Retransmissions} of our segments had to be sent again (no ACK in 3 seconds).");

        _lines.Add(connection.State == TcpState.Failed ? $"Failed: {connection.Problem}" : "Connection closed.");
        _connection = null;
        IsBusy = false;
    }

    // ----- Inside helpers -----

    // Purpose:       The DNS question finished: connect to the address, or write why the name was not found.
    // Precondition:  receives now; sender. _lookup is done.
    // Postcondition: returns nothing.
    private void AfterLookup(TimeSpan now, IFrameSender sender)
    {
        var lookup = _lookup!;
        _lookup = null;

        if (lookup.State == DnsLookupState.Found && lookup.Address is { } address)
        {
            _lines.Add(lookup.FromCache
                ? $"{_host} is {address} (from the DNS cache)."
                : $"{_host} is {address} (answered by DNS server {lookup.Server}).");
            Connect(address, now, sender);
            return;
        }

        Finish(lookup.State == DnsLookupState.NotFound
            ? $"Failed: {_host} does not exist (DNS)."
            : $"Failed: {lookup.Problem}");
    }

    // Purpose:       Opens the TCP connection to port 80 of the address.
    // Precondition:  receives address; now; sender.
    // Postcondition: returns nothing - the SYN is on its way, or the failure was written.
    private void Connect(IPv4Address address, TimeSpan now, IFrameSender sender)
    {
        try
        {
            _connection = _ip.Tcp.Connect(_ports, address, TcpPorts.Http, this, now, sender);
            _lines.Add($"Connecting to {address} port {TcpPorts.Http} from port {_connection.LocalPort} (SYN sent)...");
        }
        catch (DomainException ex)
        {
            Finish($"Failed: could not connect - {ex.Message}");
        }
    }

    // Purpose:       Ends the current page with a last line.
    // Precondition:  receives line.
    // Postcondition: returns nothing - not busy any more.
    private void Finish(string line)
    {
        _lines.Add(line);
        _connection = null;
        IsBusy = false;
    }
}
