using NetSim.Core.Common.Exceptions;   // DomainException

namespace NetSim.Core.Dns;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 24: the rules of a DNS name (e.g. "grades.school"), in one place. A name is made of parts ("labels") with dots
// between them; each part is 1-63 letters, digits or "-", and does not start or end with "-"; the whole name is at
// most 253 characters. Upper and lower case are the same name - so every name is kept in lower case.
// "static class" = only static methods - nobody builds a DnsName object
public static class DnsName
{
    // Purpose:       Checks a typed name and gives it in its kept form (lower case, no spaces around).
    // Precondition:  receives text - what was typed.
    // Postcondition: returns true and the name in "name" when it is a valid DNS name; false (and "") otherwise.
    public static bool TryNormalize(string? text, out string name)
    {
        name = string.Empty;
        var trimmed = (text ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();   // "Grades.School." -> "grades.school"

        if (trimmed.Length is 0 or > 253)
            return false;

        // Every part between the dots: 1-63 characters, a-z / 0-9 / "-", not starting or ending with "-"
        foreach (var label in trimmed.Split('.'))
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-' ||
                !label.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
                return false;
        }

        // A name made only of digits and dots would look like an IP address - not a name
        if (trimmed.All(c => char.IsAsciiDigit(c) || c == '.'))
            return false;

        name = trimmed;
        return true;
    }

    // Purpose:       Checks a typed name and gives its kept form - or throws.
    // Precondition:  receives text.
    // Postcondition: returns the name in lower case. Throws DomainException, with a clear reason, when it is not valid.
    public static string Normalize(string? text) =>
        TryNormalize(text, out var name)
            ? name
            : throw new DomainException($"\"{text?.Trim()}\" is not a valid name - use letters, digits, \"-\" and dots, e.g. grades.school.");
}
