using System.Text.Json;                    // JsonSerializer, JsonSerializerOptions, JsonException
using System.Text.Json.Serialization;      // JsonStringEnumConverter
using NetSim.Core.Common.Exceptions;       // DomainException

namespace NetSim.Core.Persistence;   // the "address" of the saved-network classes; other files reach them with "using"

// Turns a NetworkSnapshot into JSON text and back (step 13). This text is what the server stores (step 14).
// Uses System.Text.Json, which comes with .NET - nothing to install.
// "static class" = no objects - just call NetworkJson.ToJson(...) / NetworkJson.FromJson(...)
public static class NetworkJson
{
    // The settings for writing and reading, made once and shared by every call.
    // "static readonly" = one copy for the whole program, never replaced
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,                                  // one value per line, indented - easy to read
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,     // "DeviceType" is written "deviceType" - the usual JSON style
        Converters = { new JsonStringEnumConverter() },        // kinds are written as words ("Router"), not numbers (0)
    };

    // Purpose:       Writes a saved network as JSON text.
    // Precondition:  receives snapshot - the network's snapshot (not null), made by NetworkSnapshotWriter.
    // Postcondition: returns the JSON text of the whole network.
    public static string ToJson(NetworkSnapshot snapshot)
    {
        // null is not allowed - stop right away with a clear error
        ArgumentNullException.ThrowIfNull(snapshot);

        // "Serialize" = object -> text, with our settings
        return JsonSerializer.Serialize(snapshot, Options);
    }

    // Purpose:       Reads a saved network back from JSON text.
    // Precondition:  receives json - the text (may be anything - it is checked here).
    // Postcondition: returns the NetworkSnapshot written in the text (still plain data - NetworkSnapshotReader
    //                turns it into a real network). Throws DomainException when the text is empty or is not a valid saved network.
    public static NetworkSnapshot FromJson(string json)
    {
        // Empty text (null, "" or only spaces) - there is nothing to read
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new DomainException("The saved network is empty.");
        }

        // "try" = run this; if it throws a JsonException, the "catch" below runs instead of the program crashing
        try
        {
            // "Deserialize" = text -> object, with the SAME settings used for writing.
            // It returns null when the text is just the word "null"
            var snapshot = JsonSerializer.Deserialize<NetworkSnapshot>(json, Options);

            // "??" = when it is null, throw instead of handing back nothing
            return snapshot ?? throw new DomainException("The saved network is empty.");
        }
        catch (JsonException ex)
        {
            // The text is broken (a missing bracket, a word where a number should be, an unknown device kind...).
            // Throw our own error type with a clear message, and keep the original error inside it ("ex") for debugging
            throw new DomainException("The saved network could not be read - the file is damaged or is not a network.", ex);
        }
    }
}