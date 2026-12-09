using Microsoft.EntityFrameworkCore;                // UseInMemoryDatabase
using Microsoft.Extensions.Configuration;          // ConfigurationBuilder - test settings in memory
using Microsoft.Extensions.DependencyInjection;    // ServiceCollection - the same DI the server uses
using NetSim.Server.Data;                          // AppDbContext
using NetSim.Server.Dtos;                          // LoginRequest
using NetSim.Server.Models;                        // User
using NetSim.Server.Services;                      // PasswordHasher, AuthService and the services it needs

namespace NetSim.Server.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 16.10: tests of the password hashing with salt AND pepper, and of the move from the old format to the new one.
public class PasswordHasherTests
{
    [Fact]
    // Purpose:       Test - a new hash is in the current format, and the right password with the right pepper matches.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_new_hash_uses_the_current_format_and_verifies()
    {
        string stored = PasswordHasher.Hash("Secret1!", TestSecrets.Pepper);

        Assert.StartsWith("v2.", stored);                                              // the current format
        Assert.Equal(4, stored.Split('.').Length);                                     // v2 . iterations . salt . hash
        Assert.True(PasswordHasher.Verify("Secret1!", stored, TestSecrets.Pepper));    // the right password
        Assert.False(PasswordHasher.Verify("Secret2!", stored, TestSecrets.Pepper));   // a wrong one
    }

    [Fact]
    // Purpose:       Test - without the right pepper, even the RIGHT password does not match. This is the whole point
    //                of the pepper: someone who stole only the database (not the server's secrets) can't check guesses.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Without_the_pepper_even_the_right_password_does_not_match()
    {
        string stored = PasswordHasher.Hash("Secret1!", TestSecrets.Pepper);

        Assert.False(PasswordHasher.Verify("Secret1!", stored, "a-different-pepper-of-the-same-length-1234"));
    }

    [Fact]
    // Purpose:       Test - the same password hashed twice gives two different strings (a new salt each time).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_same_password_gives_a_different_hash_every_time()
    {
        Assert.NotEqual(PasswordHasher.Hash("Secret1!", TestSecrets.Pepper), PasswordHasher.Hash("Secret1!", TestSecrets.Pepper));
    }

    [Fact]
    // Purpose:       Test - an old-format hash (from before step 16.10) still verifies, and is marked for upgrade.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void An_old_hash_still_verifies_and_needs_an_upgrade()
    {
        string old = TestSecrets.LegacyHash("Secret1!");

        Assert.True(PasswordHasher.Verify("Secret1!", old, TestSecrets.Pepper));
        Assert.True(PasswordHasher.NeedsUpgrade(old));
        Assert.False(PasswordHasher.NeedsUpgrade(PasswordHasher.Hash("Secret1!", TestSecrets.Pepper)));
    }

    [Theory]
    [InlineData("")]                               // empty (an account made with Google only)
    [InlineData("not-a-hash")]                     // one part
    [InlineData("v2.100000.abc")]                  // the current mark, but missing a part
    [InlineData("v2.many.AAAA.AAAA")]              // the rounds are not a number
    [InlineData("100000.%%%%.%%%%")]               // not valid Base64
    // Purpose:       Test - a broken stored value never matches, and never throws.
    // Precondition:  receives stored - one InlineData row.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_broken_stored_hash_never_matches(string stored)
    {
        Assert.False(PasswordHasher.Verify("Secret1!", stored, TestSecrets.Pepper));
    }

    [Fact]
    // Purpose:       Test - signing in with an old-format password works AND moves it to the current format.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task Signing_in_upgrades_an_old_hash()
    {
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = TestSecrets.JwtKey, ["Security:Pepper"] = TestSecrets.Pepper })
            .Build();
        string databaseName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddSingleton(config);
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(databaseName));
        services.AddLogging();
        services.AddScoped<ClientInfo>();
        services.AddScoped<SecurityLog>();
        services.AddScoped<EmailSender>();
        services.AddScoped<TokenService>();
        services.AddScoped<AuthService>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<RequestRateLimiter>();
        using var provider = services.BuildServiceProvider();

        // A user from before step 16.10 - an old-format hash
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Users.Add(new User { Id = 1, Username = "lea", Email = "lea@test.local", PasswordHash = TestSecrets.LegacyHash("Secret1!"), EmailVerified = true });
            db.SaveChanges();
        }

        // Sign in - it must work
        using (var scope = provider.CreateScope())
        {
            var answer = await scope.ServiceProvider.GetRequiredService<AuthService>()
                .LoginAsync(new LoginRequest { Email = "lea@test.local", Password = "Secret1!" });
            Assert.True(answer.Success);
        }

        // The stored hash is now in the current format, and still matches the same password
        using (var scope = provider.CreateScope())
        {
            var user = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync(u => u.Id == 1);
            Assert.StartsWith("v2.", user.PasswordHash);
            Assert.True(PasswordHasher.Verify("Secret1!", user.PasswordHash, TestSecrets.Pepper));
        }
    }
}
