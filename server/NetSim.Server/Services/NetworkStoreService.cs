using System.Text.Json;               // JsonDocument, JsonException, JsonValueKind - check that the text is valid JSON
using Microsoft.EntityFrameworkCore;  // AsNoTracking, FirstOrDefaultAsync, DbUpdateException - asynchronous DB work
using NetSim.Server.Data;             // AppDbContext
using NetSim.Server.Dtos;             // SaveNetworkRequest, NetworkResponse
using NetSim.Server.Models;           // ProjectNetworkRecord

namespace NetSim.Server.Services;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Stores and reads the saved network of a project (step 14) - the JSON text the client builds in step 13.
// Built like ProjectStoreService: every action first checks that the project belongs to the signed-in user,
// and a project of another user gets the same answer as a project that does not exist.
// The server does not need to understand the network - it checks size, valid JSON and the format version, and stores it
public class NetworkStoreService
{
    // The biggest network text we agree to store: 512 KB of characters. A whole message is limited to 1 MB
    // (MessageFraming), so this leaves room for the encryption and the rest of the message. A network of about
    // 100 devices takes around 100 KB, so real networks fit easily - this only stops text sent to flood the database
    private const int MaxNetworkJsonLength = 512 * 1024;

    // The newest network format this server knows (NetworkSnapshot.CurrentFormatVersion on the client)
    private const int MaxFormatVersion = 1;

    private readonly AppDbContext _db;        // the database
    private readonly SecurityLog _security;   // the security log - refused access is written here

    // Purpose:       Builds the service.
    // Precondition:  receives db - the database of this request; security - the security log (both given by the DI container).
    // Postcondition: returns nothing (a constructor) - the service keeps both, to use in its methods.
    public NetworkStoreService(AppDbContext db, SecurityLog security)
    {
        _db = db;               // keep the database
        _security = security;   // keep the security log
    }

    // Purpose:       Stores the network of one project, replacing the one saved before (if any).
    // Precondition:  receives ownerId - the signed-in user's id, from the verified token; ownerEmail - their email,
    //                for the security log; request - the message data (may be null or broken - it is checked here).
    // Postcondition: returns a NetworkResponse: success + SavedAtUtc (the network is in the database), or failure +
    //                why (nothing sent, empty, too big, not valid JSON, unknown format, project not found / not theirs,
    //                saved twice at the same moment) - then the database did not change.
    public async Task<NetworkResponse> SaveAsync(int ownerId, string? ownerEmail, SaveNetworkRequest? request)
    {
        // Nothing sent, or no project id ("Guid.Empty" = all zeros = no id)
        if (request is null || request.ProjectId == Guid.Empty)
            return Fail("No network was sent.");

        // No network text
        if (string.IsNullOrWhiteSpace(request.NetworkJson))
            return Fail("The network is empty.");

        // Too big - refuse before doing any more work on it
        if (request.NetworkJson.Length > MaxNetworkJsonLength)
            return Fail("The network is too big to save.");

        // Is it valid JSON, and which format version is written in it? null = it is not a valid saved network
        var formatVersion = ReadFormatVersion(request.NetworkJson);
        if (formatVersion is null)
            return Fail("The network could not be read - it is not a valid saved network.");

        // A newer format than this server knows - the client is newer than the server
        if (formatVersion > MaxFormatVersion)
            return Fail("This network was saved by a newer version of NetSim. Update the server.");

        // The project must exist and belong to this user. null = all good; otherwise the failure to send back
        var ownerError = await CheckOwnerAsync(ownerId, ownerEmail, request.ProjectId, "save the network of");
        if (ownerError is not null)
            return ownerError;

        // Is there already a saved network for this project? (tracked, so changing it below updates the row)
        var existing = await _db.ProjectNetworks.FirstOrDefaultAsync(n => n.ProjectId == request.ProjectId);

        // No - this is the project's first save: a new row
        if (existing is null)
        {
            existing = new ProjectNetworkRecord { ProjectId = request.ProjectId };   // the row's key = the project id
            _db.ProjectNetworks.Add(existing);                                        // add it (INSERT on SaveChanges)
        }

        existing.NetworkJson = request.NetworkJson;   // the whole network
        existing.FormatVersion = formatVersion.Value; // its format version (".Value" = the number inside the "int?")
        existing.SavedAtUtc = DateTime.UtcNow;        // the server's own clock - never the client's

        // "try" = run this; if the database refuses, the "catch" below runs instead of crashing
        try
        {
            // Run the INSERT or UPDATE in the database
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Two saves of the same NEW project arrived at the same moment, and the other one created the row first.
            // Nothing was stored by this one - the client simply tries again (the next autosave does it anyway)
            return Fail("The network was being saved at the same moment. Please try again.");
        }

        // Success - tell the client when it was saved
        return new NetworkResponse { Success = true, SavedAtUtc = existing.SavedAtUtc };
    }

    // Purpose:       Reads the saved network of one project.
    // Precondition:  receives ownerId - the signed-in user's id, from the verified token; ownerEmail - their email,
    //                for the security log; projectId - the project whose network is asked for.
    // Postcondition: returns a NetworkResponse: success + NetworkJson + SavedAtUtc, or success with NetworkJson null
    //                when the project has no saved network yet (a new project); or failure when the project is not
    //                found or is not theirs. The database does not change.
    public async Task<NetworkResponse> GetAsync(int ownerId, string? ownerEmail, Guid projectId)
    {
        // No project id
        if (projectId == Guid.Empty)
            return Fail("No project was sent.");

        // The project must exist and belong to this user
        var ownerError = await CheckOwnerAsync(ownerId, ownerEmail, projectId, "read the network of");
        if (ownerError is not null)
            return ownerError;

        // Read the saved network. "AsNoTracking" = only reading, EF Core does not need to watch it for changes
        var saved = await _db.ProjectNetworks
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.ProjectId == projectId);

        // No saved network yet - not an error: the client starts this project with an empty canvas
        if (saved is null)
            return new NetworkResponse { Success = true };

        // Send the network back, with the time it was saved
        return new NetworkResponse
        {
            Success = true,
            NetworkJson = saved.NetworkJson,
            SavedAtUtc = saved.SavedAtUtc
        };
    }

    // Purpose:       Checks that a project exists and belongs to the given user.
    // Precondition:  receives ownerId, ownerEmail - the signed-in user; projectId - the project;
    //                action - a few words for the security log, e.g. "save the network of".
    // Postcondition: returns null when the project exists and is theirs. Otherwise returns the failure to send back -
    //                "Project not found." in BOTH cases (missing / someone else's), so nobody can find out which
    //                project ids exist; a project of another user is also written to the security log.
    private async Task<NetworkResponse?> CheckOwnerAsync(int ownerId, string? ownerEmail, Guid projectId, string action)
    {
        // Find the project's owner only (not the whole row). "int?" = null when there is no such project
        var projectOwnerId = await _db.Projects
            .AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => (int?)p.OwnerUserId)
            .FirstOrDefaultAsync();

        // No such project
        if (projectOwnerId is null)
            return Fail("Project not found.");

        // Someone else's project - write it to the security log, and give the same answer as for a missing project
        if (projectOwnerId != ownerId)
        {
            await _security.RecordAsync("Project access denied", ownerEmail,
                $"Tried to {action} project {projectId}, which belongs to another user");
            return Fail("Project not found.");
        }

        // The project exists and is theirs
        return null;
    }

    // Purpose:       Checks that a text is a valid saved network, and reads its format version.
    // Precondition:  receives json - the network text (not empty, not too big - already checked).
    // Postcondition: returns the format version (1 or more), or null when the text is not valid JSON, is not a JSON
    //                object, or has no whole-number "formatVersion" of 1 or more. Never throws.
    private static int? ReadFormatVersion(string json)
    {
        // "try" = run this; a broken text throws JsonException, and the "catch" turns it into null
        try
        {
            // Read the text into a JSON tree. "using" = free its memory when this method ends
            using var document = JsonDocument.Parse(json);

            // The root must be an object { ... } - not a list, a number or a plain string
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            // It must have "formatVersion" (written in camelCase by the client's NetworkJson), and it must be a whole number
            if (!document.RootElement.TryGetProperty("formatVersion", out var versionElement)
                || versionElement.ValueKind != JsonValueKind.Number
                || !versionElement.TryGetInt32(out var version))
                return null;

            // A version below 1 makes no sense. "? :" = 1 or more -> the version, otherwise null
            return version >= 1 ? version : null;
        }
        catch (JsonException)
        {
            // Not valid JSON (a missing bracket, a word that is not in quotes...)
            return null;
        }
    }

    // Purpose:       Builds a failure answer.
    // Precondition:  receives message - why it failed.
    // Postcondition: returns a NetworkResponse with Success = false and this message.
    private static NetworkResponse Fail(string message) => new() { Success = false, Message = message };
}