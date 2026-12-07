namespace NetSim.Server.Models;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The saved network of one project, as a row in the ProjectNetworks table in Postgres (step 14).
// The network itself is the JSON text the client builds (NetworkSnapshot -> NetworkJson, client step 13):
// devices, ports, IP addresses, gateways, each device's own settings, cables and canvas positions.
// One row per project at most ("one-to-one"): it is kept in its OWN table, not as a column of Projects,
// so the project list (get-projects) never drags every network along with it
public class ProjectNetworkRecord
{
    // The project this network belongs to. It is BOTH this table's key (one network per project) and a
    // foreign key to Projects.Id - see AppDbContext.OnModelCreating
    public Guid ProjectId { get; set; }

    // The project itself. A "navigation property": EF Core uses it to understand that ProjectId points to a
    // ProjectRecord, and creates the foreign-key constraint in the database. null until EF Core loads it
    public ProjectRecord? Project { get; set; }

    // The whole network as JSON text. Stored in a "jsonb" column: Postgres checks that it is valid JSON, and
    // later we can ask it questions about the content (e.g. how many devices a student's network has)
    public string NetworkJson { get; set; } = string.Empty;

    // The format version written inside the JSON (NetworkSnapshot.FormatVersion on the client, currently 1).
    // Kept in its own column too, so the server can tell old saves from new ones without reading the JSON
    public int FormatVersion { get; set; }

    // When the network was last saved (UTC). Set by the server, never taken from the client
    public DateTime SavedAtUtc { get; set; }
}