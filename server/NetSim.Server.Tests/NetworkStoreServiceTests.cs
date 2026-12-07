using Microsoft.EntityFrameworkCore;                // UseInMemoryDatabase - a database that lives only in memory, for tests
using Microsoft.Extensions.DependencyInjection;    // ServiceCollection, AddDbContext, AddScoped, CreateScope - the same DI the server uses
using NetSim.Server.Data;                          // AppDbContext
using NetSim.Server.Dtos;                          // SaveNetworkRequest, NetworkResponse
using NetSim.Server.Models;                        // User, ProjectRecord
using NetSim.Server.Services;                      // NetworkStoreService, SecurityLog, ClientInfo

namespace NetSim.Server.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 14: tests of NetworkStoreService - saving and reading the network of a project.
// They run against an IN-MEMORY database (EF Core InMemory), not against Neon: every test gets its own empty
// database, so the tests never touch real data and never depend on each other.
// What they can't check: Postgres-only rules (the "jsonb" check, the unique key under two saves at once) -
// those are checked by the real database
public class NetworkStoreServiceTests
{
    // The two users of every test: the owner of the project, and someone else
    private const int OwnerId = 1;
    private const int OtherUserId = 2;

    // The project of every test, owned by OwnerId. A fixed Guid, so every test can name it
    private static readonly Guid ProjectId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    // A tiny but valid saved network, as the client's NetworkJson writes it (camelCase, formatVersion 1)
    private const string ValidNetworkJson =
        """{"formatVersion":1,"id":"22222222-2222-2222-2222-222222222222","name":"Lab 1","devices":[],"cables":[]}""";

    // Purpose:       Builds the services of one test: an empty in-memory database with two users and one project,
    //                and everything NetworkStoreService needs (SecurityLog, ClientInfo, logging).
    // Precondition:  receives nothing.
    // Postcondition: returns the service provider. Every call makes a NEW database (its name is a new Guid),
    //                so the tests are independent of each other.
    private static ServiceProvider CreateServices()
    {
        // A new, unique name = a new, empty in-memory database
        var databaseName = Guid.NewGuid().ToString();

        // The same registrations Program.cs makes for these classes - only the database is in memory
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(databaseName));
        services.AddLogging();                        // SecurityLog writes to a logger
        services.AddScoped<ClientInfo>();             // the client's address (empty in tests)
        services.AddScoped<SecurityLog>();            // the security log - writes to the same in-memory database
        services.AddScoped<NetworkStoreService>();    // the class under test

        // Build the container
        var provider = services.BuildServiceProvider();

        // Fill the database: two users and one project that belongs to the first.
        // "using" = this scope (and its database connection) is closed at the end of the block
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();   // this scope's database
            db.Users.Add(new User { Id = OwnerId, Username = "owner", Email = "owner@test.local" });   // the project's owner
            db.Users.Add(new User { Id = OtherUserId, Username = "other", Email = "other@test.local" }); // somebody else
            db.Projects.Add(new ProjectRecord { Id = ProjectId, OwnerUserId = OwnerId, Name = "Lab 1" }); // the project
            db.SaveChanges();   // write them
        }

        // Ready
        return provider;
    }

    // Purpose:       Runs one action on a fresh NetworkStoreService, in its own scope - like one message on the real server.
    // Precondition:  receives provider - from CreateServices; action - what to do with the service.
    // Postcondition: returns the action's answer.
    private static async Task<NetworkResponse> RunAsync(ServiceProvider provider, Func<NetworkStoreService, Task<NetworkResponse>> action)
    {
        using var scope = provider.CreateScope();                                       // one scope = one request
        var store = scope.ServiceProvider.GetRequiredService<NetworkStoreService>();    // the service of this request
        return await action(store);                                                     // run it and hand back the answer
    }

    [Fact]
    // Purpose:       Test - a saved network comes back exactly as it was saved.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_saved_network_is_read_back()
    {
        using var provider = CreateServices();   // a fresh database

        // Save it as the owner
        var saved = await RunAsync(provider, s => s.SaveAsync(OwnerId, "owner@test.local",
            new SaveNetworkRequest { ProjectId = ProjectId, NetworkJson = ValidNetworkJson }));

        // Read it back as the owner
        var read = await RunAsync(provider, s => s.GetAsync(OwnerId, "owner@test.local", ProjectId));

        Assert.True(saved.Success);                       // the save worked
        Assert.NotNull(saved.SavedAtUtc);                 // and says when
        Assert.True(read.Success);                        // the read worked
        Assert.Equal(ValidNetworkJson, read.NetworkJson); // the same text came back
    }

    [Fact]
    // Purpose:       Test - a project that was never saved has no network, and that is not an error.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_project_with_no_saved_network_returns_success_and_null()
    {
        using var provider = CreateServices();   // a fresh database - nothing saved yet

        var read = await RunAsync(provider, s => s.GetAsync(OwnerId, "owner@test.local", ProjectId));

        Assert.True(read.Success);        // not a failure
        Assert.Null(read.NetworkJson);    // just no network yet - the client starts with an empty canvas
    }

    [Fact]
    // Purpose:       Test - saving again replaces the old network (one network per project).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task Saving_again_replaces_the_old_network()
    {
        using var provider = CreateServices();   // a fresh database

        // A second, different network of the same project
        const string secondJson = """{"formatVersion":1,"id":"22222222-2222-2222-2222-222222222222","name":"Lab 1 v2","devices":[],"cables":[]}""";

        // Save twice
        await RunAsync(provider, s => s.SaveAsync(OwnerId, null, new SaveNetworkRequest { ProjectId = ProjectId, NetworkJson = ValidNetworkJson }));
        await RunAsync(provider, s => s.SaveAsync(OwnerId, null, new SaveNetworkRequest { ProjectId = ProjectId, NetworkJson = secondJson }));

        // Read it back
        var read = await RunAsync(provider, s => s.GetAsync(OwnerId, null, ProjectId));

        Assert.Equal(secondJson, read.NetworkJson);   // the second one won

        // And there is still only ONE row for this project
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.ProjectNetworks.CountAsync(n => n.ProjectId == ProjectId));
    }

    [Fact]
    // Purpose:       Test - another user can't save or read the owner's network, gets "Project not found."
    //                (the same answer as for a missing project), and every try is written to the security log.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task Another_users_project_is_refused_and_logged()
    {
        using var provider = CreateServices();   // a fresh database

        // The OTHER user tries to save and to read the owner's project
        var save = await RunAsync(provider, s => s.SaveAsync(OtherUserId, "other@test.local",
            new SaveNetworkRequest { ProjectId = ProjectId, NetworkJson = ValidNetworkJson }));
        var read = await RunAsync(provider, s => s.GetAsync(OtherUserId, "other@test.local", ProjectId));

        Assert.False(save.Success);                         // refused
        Assert.Equal("Project not found.", save.Message);   // with the "not found" answer, not "not yours"
        Assert.False(read.Success);                         // refused
        Assert.Equal("Project not found.", read.Message);

        // Nothing was stored, and both tries are in the security log
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(0, await db.ProjectNetworks.CountAsync());
        Assert.Equal(2, await db.SecurityEvents.CountAsync(e => e.EventType == "Project access denied"));
    }

    [Fact]
    // Purpose:       Test - a project id that does not exist is refused.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_missing_project_is_refused()
    {
        using var provider = CreateServices();   // a fresh database

        var save = await RunAsync(provider, s => s.SaveAsync(OwnerId, null,
            new SaveNetworkRequest { ProjectId = Guid.NewGuid(), NetworkJson = ValidNetworkJson }));   // a random, unknown id

        Assert.False(save.Success);
        Assert.Equal("Project not found.", save.Message);
    }

    [Theory]
    [InlineData("this is not json")]                          // not JSON at all
    [InlineData("{\"formatVersion\":1")]                       // a missing closing bracket
    [InlineData("[1,2,3]")]                                    // JSON, but a list and not an object
    [InlineData("{\"name\":\"Lab 1\"}")]                        // an object with no formatVersion
    [InlineData("{\"formatVersion\":\"one\"}")]                 // formatVersion is not a number
    [InlineData("{\"formatVersion\":0}")]                       // formatVersion below 1
    [InlineData("{\"formatVersion\":99}")]                      // a format newer than this server knows
    [InlineData("")]                                           // empty
    // Purpose:       Test - each bad network text is refused, and nothing is stored.
    // Precondition:  receives json - one InlineData row.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_bad_network_text_is_refused(string json)
    {
        using var provider = CreateServices();   // a fresh database

        var save = await RunAsync(provider, s => s.SaveAsync(OwnerId, null,
            new SaveNetworkRequest { ProjectId = ProjectId, NetworkJson = json }));

        Assert.False(save.Success);                  // refused
        Assert.False(string.IsNullOrEmpty(save.Message));   // with a reason

        // Nothing was stored
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(0, await db.ProjectNetworks.CountAsync());
    }

    [Fact]
    // Purpose:       Test - a network bigger than the limit (512 KB) is refused.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_network_that_is_too_big_is_refused()
    {
        using var provider = CreateServices();   // a fresh database

        // Valid JSON, but with a name of 600,000 letters - over the limit. "new string('a', n)" = n times the letter a
        var hugeJson = "{\"formatVersion\":1,\"name\":\"" + new string('a', 600_000) + "\"}";

        var save = await RunAsync(provider, s => s.SaveAsync(OwnerId, null,
            new SaveNetworkRequest { ProjectId = ProjectId, NetworkJson = hugeJson }));

        Assert.False(save.Success);
        Assert.Equal("The network is too big to save.", save.Message);
    }

    [Fact]
    // Purpose:       Test - a message with no data (null) is refused, without crashing.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_missing_request_is_refused()
    {
        using var provider = CreateServices();   // a fresh database

        var save = await RunAsync(provider, s => s.SaveAsync(OwnerId, null, null));     // no data at all
        var read = await RunAsync(provider, s => s.GetAsync(OwnerId, null, Guid.Empty)); // no project id

        Assert.False(save.Success);
        Assert.False(read.Success);
    }
}
