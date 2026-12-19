using System.Text;                     // StringBuilder
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Simulation;          // IFrameSender
using NetSim.Core.Tcp;                 // ITcpApplication, TcpConnection

namespace NetSim.Core.Web;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25: the WEB SERVER of a Server device - it waits for calls on TCP port 80. On every connection it collects the
// request until the blank line, answers with the page (200 OK) or "no such page" (404 Not Found), and closes (FIN).
// A new server has one page ready: "/" (decision 6).
// THREADS: used only on the thread that owns the network (the UI thread).
// ": ITcpApplication" = it is a program that talks over TCP connections. "sealed" = no other class can be built on it
public sealed class WebServer : ITcpApplication
{
    // The most pages one server holds, and the longest request it reads
    public const int MaxPages = 32;
    public const int MaxRequestLength = 2000;

    // The text of the page every new server starts with
    public const string WelcomeText = "Welcome! This page comes from the web server of this Server.";

    private readonly Dictionary<string, WebPage> _pages = new(StringComparer.Ordinal);   // path -> page
    private readonly Dictionary<TcpConnection, StringBuilder> _requests = [];           // what each connection sent so far

    // Purpose:       Builds a web server with the "/" page.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing (a constructor).
    public WebServer() => AddPage(WebPage.Create("/", WelcomeText));

    // The pages, sorted by path (a new list - changing the server later does not change it)
    public IReadOnlyList<WebPage> Pages => _pages.Values.OrderBy(p => p.Path, StringComparer.Ordinal).ToList();

    // How many requests it answered (200 or 404) since the project opened
    public int RequestsAnswered { get; private set; }

    // Purpose:       Adds a page.
    // Precondition:  receives page - a checked page (WebPage.Create).
    // Postcondition: returns nothing. Throws DomainException when the path already has a page, or there are MaxPages.
    public void AddPage(WebPage page)
    {
        ArgumentNullException.ThrowIfNull(page);   // null is not allowed

        if (_pages.ContainsKey(page.Path))
            throw new DomainException($"{page.Path} already has a page - remove it first to change its text.");

        if (_pages.Count >= MaxPages)
            throw new DomainException($"A web server holds at most {MaxPages} pages.");

        _pages[page.Path] = page;
    }

    // Purpose:       Removes the page of a path.
    // Precondition:  receives path - exactly as it was added.
    // Postcondition: returns true when it was there (and is gone now).
    public bool RemovePage(string path) => _pages.Remove((path ?? string.Empty).Trim());

    // Purpose:       Replaces all the pages (loading a saved project).
    // Precondition:  receives pages.
    // Postcondition: returns nothing - a second page of a path, or one beyond MaxPages, is skipped.
    public void ReplacePages(IEnumerable<WebPage> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);

        _pages.Clear();
        foreach (var page in pages)
        {
            if (_pages.Count < MaxPages)
                _pages.TryAdd(page.Path, page);
        }
    }

    // ----- ITcpApplication: what the connections tell it -----

    // Purpose:       A browser connected - start collecting its request.
    // Precondition:  receives connection; now; sender (not used).
    // Postcondition: returns nothing.
    public void OnConnected(TcpConnection connection, TimeSpan now, IFrameSender sender) =>
        _requests[connection] = new StringBuilder();

    // Purpose:       Part of a request arrived - once the blank line is in, answer and close.
    // Precondition:  receives connection; data; now; sender.
    // Postcondition: returns nothing - the answer and the FIN are on their way when the request is complete.
    public void OnDataReceived(TcpConnection connection, string data, TimeSpan now, IFrameSender sender)
    {
        // Already answered (or never connected) - nothing more to read
        if (!_requests.TryGetValue(connection, out var request))
            return;

        request.Append(data);
        var text = request.ToString();

        // Not complete yet - wait for more (unless it is far too long: then it is not a real request)
        if (!text.Contains(HttpText.HeaderEnd, StringComparison.Ordinal))
        {
            if (text.Length > MaxRequestLength)
                Answer(connection, HttpText.Response(400, "Bad Request", "The request is too long."), now, sender);
            return;
        }

        // GET <path>: the page, or 404; anything else: 400
        var path = HttpText.PathOfRequest(text);
        var response = path is null
            ? HttpText.Response(400, "Bad Request", "This server understands only GET requests.")
            : _pages.TryGetValue(path, out var page)
                ? HttpText.Response(200, "OK", page.Text)
                : HttpText.Response(404, "Not Found", $"This server has no page {path}.");

        Answer(connection, response, now, sender);
    }

    // Purpose:       The browser finished sending before its request was complete - close our side too.
    // Precondition:  receives connection; now; sender.
    // Postcondition: returns nothing.
    public void OnPeerFinished(TcpConnection connection, TimeSpan now, IFrameSender sender)
    {
        _requests.Remove(connection);
        connection.Close(now, sender);
    }

    // Purpose:       The connection ended - forget what it sent.
    // Precondition:  receives connection.
    // Postcondition: returns nothing.
    public void OnEnded(TcpConnection connection) => _requests.Remove(connection);

    // Purpose:       Sends the response and closes (the server says FIN first, like HTTP/1.0).
    // Precondition:  receives connection; response; now; sender.
    // Postcondition: returns nothing - nothing more is read from this connection.
    private void Answer(TcpConnection connection, string response, TimeSpan now, IFrameSender sender)
    {
        _requests.Remove(connection);
        RequestsAnswered++;
        connection.Send(response, now, sender);
        connection.Close(now, sender);
    }
}
