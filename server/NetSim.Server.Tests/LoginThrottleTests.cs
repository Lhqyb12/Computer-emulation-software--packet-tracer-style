using Microsoft.EntityFrameworkCore;                // UseInMemoryDatabase
using Microsoft.Extensions.Configuration;          // ConfigurationBuilder - test settings in memory
using Microsoft.Extensions.DependencyInjection;    // ServiceCollection - the same DI the server uses
using NetSim.Server.Data;                          // AppDbContext
using NetSim.Server.Dtos;                          // LoginRequest
using NetSim.Server.Models;                        // User
using NetSim.Server.Services;                      // LoginThrottle, AuthService, PasswordHasher, ClientInfo

namespace NetSim.Server.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 16.4: tests of the sign-in lock. Two groups:
//   1) LoginThrottle alone, with a FAKE clock - so "after 5 minutes it opens again" is tested in a millisecond.
//   2) The real sign-in (AuthService.LoginAsync) with an in-memory database - the whole story from the user's side.
public class LoginThrottleTests
{
    // A clock the test controls. TimeProvider is .NET's "where does now come from" class; the server uses the real one
    // (TimeProvider.System), and this one only moves when the test says so
    internal sealed class FakeClock : TimeProvider
    {
        // The time this clock shows. Starts at a fixed moment, so every run is the same
        private DateTimeOffset _now = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

        // Purpose:       The time now, as this clock says (the only method TimeProvider needs from us).
        // Precondition:  receives nothing.
        // Postcondition: returns the clock's current time.
        public override DateTimeOffset GetUtcNow() => _now;

        // Purpose:       Moves the clock forward.
        // Precondition:  receives by - how much.
        // Postcondition: returns nothing - "now" is later by that much.
        public void Advance(TimeSpan by) => _now += by;
    }

    private const string Email = "lea@test.local";   // the account in every test
    private const string Ip = "10.0.0.1";            // the address of the "attacker" / user in every test

    // ----- 1) LoginThrottle alone -----

    [Fact]
    // Purpose:       Test - 4 failures are allowed, the 5th locks, and the lock lasts 5 minutes.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_fifth_failure_locks_for_five_minutes()
    {
        var throttle = new LoginThrottle(new FakeClock());

        // Four failures - still open
        for (int i = 0; i < 4; i++)
            Assert.False(throttle.RecordFailure(Email, Ip));
        Assert.Null(throttle.GetRemainingLock(Email, Ip));

        // The 5th - "true" = it started a lock, and 5 minutes are left
        Assert.True(throttle.RecordFailure(Email, Ip));
        Assert.Equal(LoginThrottle.Window, throttle.GetRemainingLock(Email, Ip));
    }

    [Fact]
    // Purpose:       Test - when the 5 minutes are over, sign-in opens again.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_lock_ends_after_the_window()
    {
        var clock = new FakeClock();
        var throttle = new LoginThrottle(clock);
        for (int i = 0; i < 5; i++)
            throttle.RecordFailure(Email, Ip);

        clock.Advance(TimeSpan.FromMinutes(4));              // 4 minutes later - still locked
        Assert.NotNull(throttle.GetRemainingLock(Email, Ip));

        clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));   // just over 5 minutes - open again
        Assert.Null(throttle.GetRemainingLock(Email, Ip));
    }

    [Fact]
    // Purpose:       Test - failures spread over more than 5 minutes never add up to a lock.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Failures_far_apart_do_not_lock()
    {
        var clock = new FakeClock();
        var throttle = new LoginThrottle(clock);

        // 10 failures, 2 minutes apart: every 5-minute window holds at most 3 of them
        for (int i = 0; i < 10; i++)
        {
            Assert.False(throttle.RecordFailure(Email, Ip));
            clock.Advance(TimeSpan.FromMinutes(2));
        }
        Assert.Null(throttle.GetRemainingLock(Email, Ip));
    }

    [Fact]
    // Purpose:       Test - a successful sign-in clears the account's count.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_success_clears_the_account_count()
    {
        var throttle = new LoginThrottle(new FakeClock());
        for (int i = 0; i < 4; i++)
            throttle.RecordFailure(Email, Ip);

        throttle.RecordSuccess(Email, Ip);   // the right password

        // Four more failures - still open, because counting started again from zero
        for (int i = 0; i < 4; i++)
            Assert.False(throttle.RecordFailure(Email, Ip));
        Assert.Null(throttle.GetRemainingLock(Email, Ip));
    }

    [Fact]
    // Purpose:       Test - a lock made from one address does NOT lock the real user on another address.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_lock_from_another_address_does_not_lock_the_real_user()
    {
        var throttle = new LoginThrottle(new FakeClock());
        for (int i = 0; i < 5; i++)
            throttle.RecordFailure(Email, "10.6.6.6");   // the attacker's address

        Assert.NotNull(throttle.GetRemainingLock(Email, "10.6.6.6"));   // the attacker is locked
        Assert.Null(throttle.GetRemainingLock(Email, Ip));              // the real user, from her address, is not
    }

    [Fact]
    // Purpose:       Test - one address trying MANY accounts is locked after 20 failures ("password spraying").
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Many_accounts_from_one_address_lock_the_address()
    {
        var throttle = new LoginThrottle(new FakeClock());

        // 20 different emails, one wrong password each - no single account reaches 5
        for (int i = 0; i < 20; i++)
            throttle.RecordFailure($"user{i}@test.local", Ip);

        // The address itself is locked now - even for an email it never tried
        Assert.NotNull(throttle.GetRemainingLock("someone.new@test.local", Ip));
    }

    [Fact]
    // Purpose:       Test - "Lea@Test.local " and "lea@test.local" are counted as the same account.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Upper_case_and_spaces_do_not_dodge_the_count()
    {
        var throttle = new LoginThrottle(new FakeClock());
        string[] spellings = ["lea@test.local", "LEA@test.local", " Lea@Test.Local", "lea@TEST.local ", "Lea@test.local"];

        foreach (var spelling in spellings)
            throttle.RecordFailure(spelling, Ip);

        Assert.NotNull(throttle.GetRemainingLock(Email, Ip));
    }

    // ----- 2) The real sign-in -----

    [Fact]
    // Purpose:       Test - after 5 wrong passwords, even the RIGHT password is refused with the lock message.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task After_five_wrong_passwords_even_the_right_one_is_refused()
    {
        // An in-memory database with one verified user whose password is "Secret1!"
        var services = new ServiceCollection();
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = TestSecrets.JwtKey, ["Security:Pepper"] = TestSecrets.Pepper })
            .Build();
        services.AddSingleton(config);
        // The name is chosen ONCE, outside the lambda - the lambda runs again for every scope, and a new name there would
        // give every scope its own, empty database (the users added below would never be found)
        string databaseName = Guid.NewGuid().ToString();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(databaseName));
        services.AddLogging();
        services.AddScoped<ClientInfo>();
        services.AddScoped<SecurityLog>();
        services.AddScoped<EmailSender>();
        services.AddScoped<TokenService>();
        services.AddScoped<AuthService>();
        services.AddSingleton<TimeProvider>(new FakeClock());
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<RequestRateLimiter>();   // step 16.5: AuthService needs it too
        using var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Users.Add(new User { Id = 1, Username = "lea", Email = Email, PasswordHash = TestSecrets.LegacyHash("Secret1!"), EmailVerified = true });
            db.SaveChanges();
        }

        // Purpose:       One sign-in, like one message from the client at address Ip.
        // Precondition:  receives password - what was typed.
        // Postcondition: returns the server's answer.
        async Task<AuthResponse> SignInAsync(string password)
        {
            using var scope = provider.CreateScope();
            scope.ServiceProvider.GetRequiredService<ClientInfo>().IpAddress = Ip;   // what the router does
            return await scope.ServiceProvider.GetRequiredService<AuthService>()
                .LoginAsync(new LoginRequest { Email = Email, Password = password });
        }

        // 5 wrong passwords
        for (int i = 0; i < 5; i++)
            Assert.False((await SignInAsync("Wrong1!")).Success);

        // Now the RIGHT one - refused, with the lock message
        var answer = await SignInAsync("Secret1!");
        Assert.False(answer.Success);
        Assert.Contains("Too many failed sign-in attempts", answer.Message);
    }
}
