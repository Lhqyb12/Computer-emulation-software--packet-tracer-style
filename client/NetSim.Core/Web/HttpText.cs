using System.Globalization;   // CultureInfo - numbers written the same way on every computer

namespace NetSim.Core.Web;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25: the "language" a browser and a web server speak inside the TCP connection - HTTP (lesson 5). Both are plain
// text; a blank line ("\r\n\r\n") ends the header lines:
//   request:   "GET /grades HTTP/1.1\r\nHost: grades.school\r\n\r\n"
//   response:  "HTTP/1.1 200 OK\r\nContent-Length: 42\r\n\r\n<the page's text>"   (or 404 Not Found / 400 Bad Request)
// "static" = only helpers, nobody builds an HttpText
public static class HttpText
{
    // The end of a line, and the blank line that ends the header lines
    public const string LineEnd = "\r\n";
    public const string HeaderEnd = "\r\n\r\n";

    // Purpose:       Writes a browser's request.
    // Precondition:  receives host - the name or address that was typed; path - e.g. "/grades".
    // Postcondition: returns the request text.
    public static string Request(string host, string path) =>
        $"GET {path} HTTP/1.1{LineEnd}Host: {host}{HeaderEnd}";

    // Purpose:       Writes a server's response.
    // Precondition:  receives code - e.g. 200; reason - e.g. "OK"; body - the page's text (or an explanation).
    // Postcondition: returns the response text.
    public static string Response(int code, string reason, string body) =>
        $"HTTP/1.1 {code.ToString(CultureInfo.InvariantCulture)} {reason}{LineEnd}" +
        $"Content-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}{HeaderEnd}{body}";

    // Purpose:       Reads the path out of a complete request ("GET <path> HTTP/1.1").
    // Precondition:  receives request - the text up to and including the blank line.
    // Postcondition: returns the path, or null when the first line is not a GET request.
    public static string? PathOfRequest(string request)
    {
        var firstLine = request.Split(LineEnd)[0];
        var parts = firstLine.Split(' ');
        return parts is ["GET", var path, var version] && version.StartsWith("HTTP/", StringComparison.Ordinal)
            ? path
            : null;
    }

    // Purpose:       Reads a complete response.
    // Precondition:  receives response - all the text the server sent; code, reason, body - "out" boxes.
    // Postcondition: returns true when its first line is "HTTP/1.1 <number> <reason>" and the blank line is there (then
    //                the boxes hold the values); otherwise false.
    public static bool TryParseResponse(string response, out int code, out string reason, out string body)
    {
        code = 0;
        reason = string.Empty;
        body = string.Empty;

        var headerEnd = response.IndexOf(HeaderEnd, StringComparison.Ordinal);
        if (headerEnd < 0)
            return false;

        var parts = response[..headerEnd].Split(LineEnd)[0].Split(' ', 3);
        if (parts.Length < 2 || !parts[0].StartsWith("HTTP/", StringComparison.Ordinal) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out code))
            return false;

        reason = parts.Length == 3 ? parts[2] : string.Empty;
        body = response[(headerEnd + HeaderEnd.Length)..];
        return true;
    }
}
