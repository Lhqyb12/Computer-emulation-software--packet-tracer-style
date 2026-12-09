using System.Text.Json;                            // JsonDocument, JsonSerializer - build messages and read answers
using Microsoft.EntityFrameworkCore;                // UseInMemoryDatabase
using Microsoft.Extensions.Configuration;          // ConfigurationBuilder - test settings in memory
using Microsoft.Extensions.DependencyInjection;    // ServiceCollection - the same DI the server uses
using Microsoft.Extensions.Logging;                // ILoggerFactory - the router creates its loggers from it
using Microsoft.IdentityModel.JsonWebTokens;       // JsonWebTokenHandler - reads a token's expiry time
using NetSim.Server.Data;                          // AppDbContext
using NetSim.Server.Models;                        // User
using NetSim.Server.Networking;                    // MessageRouter
using NetSim.Server.Services;                      // TokenService, AuthService, PasswordHasher...

namespace NetSim.Server.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 16.6: tests of the session policy chosen for the project - a new sign-in ends the previous session, a password
// reset ends every session, and a token lives 8 hours. They go through the real MessageRouter, exactly like messages
// from a client, so they check the whole path: sign in -> token -> a later request with that token.
public class SessionTests
{
    private const string Email = "lea@test.local";   // the user of every test
    private const string Password = "Secret1!";      // her password

    // Purpose:       Builds a router and all the services it needs, with an in-memory database and one verified user.
    // Precondition:  receives nothing.
    // Postcondition: returns the router and the service provider (to look into the database).
    private static (MessageRouter Router, ServiceProvider Provider) CreateServer()
    {
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = TestSecrets.JwtKey, ["Security:Pepper"] = TestSecrets.Pepper })
            .Build();

        string databaseName = Guid.NewGuid().ToString();   // chosen once - every scope shares this one database
        var services = new ServiceCollection();
        services.AddSingleton(config);
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(databaseName));
        services.AddLogging();
        services.AddScoped<ClientInfo>();
        services.AddScoped<SecurityLog>();
        services.AddScoped<EmailSender>();
        services.AddScoped<TokenService>();
        services.AddScoped<AuthService>();
        services.AddScoped<ProjectStoreService>();   // "get-projects" - a simple signed-in request to try tokens with
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<RequestRateLimiter>();
        var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Users.Add(new User { Id = 1, Username = "lea", Email = Email, PasswordHash = TestSecrets.LegacyHash(Password), EmailVerified = true });
            db.SaveChanges();
        }

        var router = new MessageRouter(provider.GetRequiredService<IServiceScopeFactory>(), provider.GetRequiredService<ILoggerFactory>());
        return (router, provider);
    }

    // Purpose:       Sends one message through the router, like a client does.
    // Precondition:  receives router; type - the message type; data - its data; token - the JWT ("" when none).
    // Postcondition: returns the answer as a JSON document (the caller disposes it).
    private static async Task<JsonDocument> SendAsync(MessageRouter router, string type, object data, string token = "")
    {
        // The same shape the client sends: { "type": ..., "token": ..., "data": { ... } }
        string message = JsonSerializer.Serialize(new { type, token, data }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return JsonDocument.Parse(await router.HandleAsync(message, "127.0.0.1"));
    }

    // Purpose:       Signs in and returns the token.
    // Precondition:  receives router.
    // Postcondition: returns the token the server gave (the test fails if the sign-in failed).
    private static async Task<string> SignInAsync(MessageRouter router)
    {
        using var answer = await SendAsync(router, "login", new { email = Email, password = Password });
        Assert.True(answer.RootElement.GetProperty("success").GetBoolean());
        return answer.RootElement.GetProperty("token").GetString()!;
    }

    // Purpose:       Says whether a token is still accepted, by trying a simple signed-in request with it.
    // Precondition:  receives router; token.
    // Postcondition: returns true when "get-projects" succeeded with this token.
    private static async Task<bool> IsAcceptedAsync(MessageRouter router, string token)
    {
        using var answer = await SendAsync(router, "get-projects", new { }, token);
        return answer.RootElement.GetProperty("success").GetBoolean();
    }

    [Fact]
    // Purpose:       Test - signing in again (on "another computer") ends the first session; the new one works.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_new_sign_in_ends_the_previous_session()
    {
        var (router, provider) = CreateServer();
        using (provider)
        {
            string first = await SignInAsync(router);    // computer 1
            Assert.True(await IsAcceptedAsync(router, first));

            string second = await SignInAsync(router);   // computer 2, the same user

            Assert.False(await IsAcceptedAsync(router, first));   // computer 1 is out
            Assert.True(await IsAcceptedAsync(router, second));   // computer 2 works
        }
    }

    [Fact]
    // Purpose:       Test - a password reset ends every session at once.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_password_reset_ends_every_session()
    {
        var (router, provider) = CreateServer();
        using (provider)
        {
            string token = await SignInAsync(router);

            // Put a known reset code on the user, as if "forgot password" had emailed it
            using (var scope = provider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var user = await db.Users.SingleAsync(u => u.Id == 1);
                user.ResetCodeHash = TestSecrets.LegacyHash("123456");
                user.ResetCodeExpiresAt = DateTime.UtcNow.AddMinutes(10);
                await db.SaveChangesAsync();
            }

            // Reset the password with that code
            using (var answer = await SendAsync(router, "reset-password", new { email = Email, code = "123456", newPassword = "NewSecret1!" }))
                Assert.True(answer.RootElement.GetProperty("success").GetBoolean());

            // The token from before the reset is refused now
            Assert.False(await IsAcceptedAsync(router, token));
        }
    }

    [Fact]
    // Purpose:       Test - a new token is valid for 8 hours.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_token_lives_eight_hours()
    {
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = TestSecrets.JwtKey, ["Security:Pepper"] = TestSecrets.Pepper })
            .Build();
        string token = new TokenService(config).CreateToken(new User { Id = 1, Email = Email, Role = "User" });

        // The expiry time written inside the token ("ValidTo"), compared with 8 hours from now - within a minute
        DateTime validTo = new JsonWebTokenHandler().ReadJsonWebToken(token).ValidTo;
        Assert.InRange(validTo, DateTime.UtcNow.AddHours(8).AddMinutes(-1), DateTime.UtcNow.AddHours(8).AddMinutes(1));
    }
}
