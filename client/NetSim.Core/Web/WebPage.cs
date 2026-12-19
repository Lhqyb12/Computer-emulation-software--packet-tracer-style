using NetSim.Core.Common.Exceptions;   // DomainException

namespace NetSim.Core.Web;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25: ONE page of a web server - its PATH (e.g. "/grades", the part of the address after the name) and its TEXT
// (decision 6: plain text, no design and no pictures).
// "sealed record" = a small class that only holds values; the constructor is private - build one with Create, which
// checks the values
public sealed record WebPage
{
    // The longest path, and the longest text of one page
    public const int MaxPathLength = 64;
    public const int MaxTextLength = 2000;

    // Purpose:       Builds a page from checked values (only Create calls it).
    // Precondition:  receives path; text - both checked.
    // Postcondition: returns nothing (a constructor).
    private WebPage(string path, string text)
    {
        Path = path;
        Text = text;
    }

    public string Path { get; }   // e.g. "/" (the main page) or "/grades"
    public string Text { get; }   // what the browser shows

    // Purpose:       Checks the values and builds a page.
    // Precondition:  receives path - as typed (e.g. "/grades"); text - the page's text.
    // Postcondition: returns the page (the path without spaces around it). Throws DomainException, with the reason,
    //                when the path is not valid or the text is empty / too long.
    public static WebPage Create(string? path, string? text)
    {
        var trimmed = (path ?? string.Empty).Trim();
        if (!IsValidPath(trimmed))
            throw new DomainException($"\"{trimmed}\" is not a valid path - start with \"/\" and use letters, digits, \"-\", \"_\", \".\" and \"/\" (at most {MaxPathLength} characters), e.g. /grades.");

        if (string.IsNullOrWhiteSpace(text))
            throw new DomainException("Type the page's text.");

        if (text.Length > MaxTextLength)
            throw new DomainException($"A page has at most {MaxTextLength} characters.");

        return new WebPage(trimmed, text);
    }

    // Purpose:       Is this a valid path? Starts with "/", 1 to 64 characters of English letters, digits, - _ . /
    // Precondition:  receives path (may be null).
    // Postcondition: returns true when it is valid. (Upper and lower case are different paths - like real web servers.)
    public static bool IsValidPath(string? path) =>
        path is { Length: > 0 and <= MaxPathLength } && path[0] == '/' &&
        path.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/');
}
