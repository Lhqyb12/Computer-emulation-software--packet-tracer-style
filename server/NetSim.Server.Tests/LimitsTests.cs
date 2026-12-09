using Microsoft.EntityFrameworkCore;                // UseInMemoryDatabase
using Microsoft.Extensions.Configuration;          // ConfigurationBuilder - test settings in memory
using Microsoft.Extensions.DependencyInjection;    // ServiceCollection - the same DI the server uses
using NetSim.Server.Data;                          // AppDbContext
using NetSim.Server.Dtos;                          // RegisterRequest, LoginRequest, ProjectDto
using NetSim.Server.Models;                        // User
using NetSim.Server.Services;                      // StartupChecks, PasswordPolicy, AuthService, ProjectStoreService...

namespace NetSim.Server.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 16.8: tests of the limits - the token key must be long enough, and texts that come from clients (a user name,
// a password, a project description) can't be endlessly long.
public class LimitsTests
{
    // Purpose:       Builds settings that hold the two secrets StartupChecks looks at.
    // Precondition:  receives key - the Jwt:Key value; pepper - the Security:Pepper value (step 16.10; the test pepper
    //                when not given). null = that secret is missing.
    // Postcondition: returns the settings.
    private static IConfiguration ConfigWithKey(string? key, string? pepper = TestSecrets.Pepper) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = key, ["Security:Pepper"] = pepper })
        .Build();

    [Fact]
    // Purpose:       Test - a missing or short token key is a problem; a long one is fine.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_token_key_must_be_at_least_32_bytes()
    {
        Assert.NotNull(StartupChecks.FindProblem(ConfigWithKey(null)));                      // missing
        Assert.NotNull(StartupChecks.FindProblem(ConfigWithKey("short-key")));               // 9 bytes
        Assert.NotNull(StartupChecks.FindProblem(ConfigWithKey(new string('k', 31))));       // 31 bytes - one short
        Assert.Null(StartupChecks.FindProblem(ConfigWithKey(new string('k', 32))));          // exactly 32 - fine
    }

    [Fact]
    // Purpose:       Test (step 16.10) - a missing or short pepper is a problem too.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_pepper_must_be_at_least_32_bytes()
    {
        string goodKey = new string('k', 32);
        Assert.NotNull(StartupChecks.FindProblem(ConfigWithKey(goodKey, pepper: null)));                    // missing
        Assert.NotNull(StartupChecks.FindProblem(ConfigWithKey(goodKey, pepper: new string('p', 31))));     // one short
        Assert.Null(StartupChecks.FindProblem(ConfigWithKey(goodKey, pepper: new string('p', 32))));        // fine
    }

    [Fact]
    // Purpose:       Test - the problem message never shows the key itself.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_problem_message_does_not_reveal_the_key()
    {
        string problem = StartupChecks.FindProblem(ConfigWithKey("my-secret-but-too-short"))!;
        Assert.DoesNotContain("my-secret-but-too-short", problem);
    }

    [Fact]
    // Purpose:       Test - a password longer than 128 characters is refused by the policy.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_password_longer_than_the_limit_is_refused()
    {
        string tooLong = "Aa1!" + new string('x', PasswordPolicy.MaxLength);   // 132 characters, strong otherwise
        Assert.NotNull(PasswordPolicy.Validate(tooLong, "lea"));
    }

    // Purpose:       Builds the services with an in-memory database and one verified user (id 1, "lea@test.local").
    // Precondition:  receives nothing.
    // Postcondition: returns the provider.
    private static ServiceProvider CreateServices()
    {
        string databaseName = Guid.NewGuid().ToString();   // chosen once - every scope shares this one database
        var services = new ServiceCollection();
        services.AddSingleton(ConfigWithKey("test-only-key-that-is-long-enough-1234567890"));
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(databaseName));
        services.AddLogging();
        services.AddScoped<ClientInfo>();
        services.AddScoped<SecurityLog>();
        services.AddScoped<EmailSender>();
        services.AddScoped<TokenService>();
        services.AddScoped<AuthService>();
        services.AddScoped<ProjectStoreService>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<RequestRateLimiter>();
        var provider = services.BuildServiceProvider();

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Users.Add(new User { Id = 1, Username = "lea", Email = "lea@test.local", PasswordHash = TestSecrets.LegacyHash("Secret1!"), EmailVerified = true });
        db.SaveChanges();
        return provider;
    }

    [Fact]
    // Purpose:       Test - registering with a user name of 51 characters is refused.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_user_name_longer_than_the_limit_is_refused()
    {
        using var provider = CreateServices();
        using var scope = provider.CreateScope();
        var answer = await scope.ServiceProvider.GetRequiredService<AuthService>()
            .RegisterAsync(new RegisterRequest { Username = new string('n', 51), Email = "new@test.local", Password = "Secret1!" });

        Assert.False(answer.Success);
        Assert.Contains("user name", answer.Message);
    }

    [Fact]
    // Purpose:       Test - signing in with a password of a million characters is refused at once, without hashing it.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_huge_password_at_sign_in_is_refused()
    {
        using var provider = CreateServices();
        using var scope = provider.CreateScope();
        var answer = await scope.ServiceProvider.GetRequiredService<AuthService>()
            .LoginAsync(new LoginRequest { Email = "lea@test.local", Password = new string('p', 1_000_000) });

        Assert.False(answer.Success);
        Assert.Equal("Wrong email or password.", answer.Message);   // the same answer as any wrong password
    }

    [Fact]
    // Purpose:       Test - a project description longer than 500 characters is refused.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_project_description_longer_than_the_limit_is_refused()
    {
        using var provider = CreateServices();
        using var scope = provider.CreateScope();
        var project = new ProjectDto
        {
            Id = Guid.NewGuid(),
            Name = "Lab",
            Description = new string('d', ProjectStoreService.MaxDescriptionLength + 1),
            CreatedAtUtc = DateTime.UtcNow,
            LastModifiedAtUtc = DateTime.UtcNow,
            SchemaVersion = 1
        };

        var answer = await scope.ServiceProvider.GetRequiredService<ProjectStoreService>().SaveAsync(1, "lea@test.local", project);

        Assert.False(answer.Success);
        Assert.Contains("description", answer.Message);
    }
}
