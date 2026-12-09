using Microsoft.EntityFrameworkCore;                // UseInMemoryDatabase
using Microsoft.Extensions.Configuration;          // ConfigurationBuilder - test settings in memory
using Microsoft.Extensions.DependencyInjection;    // ServiceCollection - the same DI the server uses
using NetSim.Server.Data;                          // AppDbContext
using NetSim.Server.Dtos;                          // ForgotPasswordRequest
using NetSim.Server.Models;                        // User, ClassroomRecord
using NetSim.Server.Services;                      // RequestRateLimiter, AuthService, ClassroomStoreService, ClientInfo

namespace NetSim.Server.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 16.5: tests of "at most N times per window". Three groups:
//   1) RequestRateLimiter alone, with the fake clock from LoginThrottleTests;
//   2) asking for a password reset code (AuthService) - the 4th request in 15 minutes sends no new code;
//   3) joining a class (ClassroomStoreService) - after 10 attempts even the RIGHT code is refused.
public class RequestRateLimiterTests
{
    // ----- 1) The limiter alone -----

    [Fact]
    // Purpose:       Test - N uses are allowed, the next one is refused, and a new window allows again.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_limit_holds_inside_the_window_and_resets_after_it()
    {
        var clock = new LoginThrottleTests.FakeClock();
        var limiter = new RequestRateLimiter(clock);
        var window = TimeSpan.FromMinutes(15);

        // 3 allowed, the 4th refused
        for (int i = 0; i < 3; i++)
            Assert.True(limiter.TryAcquire("k", 3, window));
        Assert.False(limiter.TryAcquire("k", 3, window));

        // 15 minutes later - a new window, allowed again
        clock.Advance(window);
        Assert.True(limiter.TryAcquire("k", 3, window));
    }

    [Fact]
    // Purpose:       Test - different keys are counted apart.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Different_keys_do_not_share_a_count()
    {
        var limiter = new RequestRateLimiter(new LoginThrottleTests.FakeClock());

        Assert.True(limiter.TryAcquire("a", 1, TimeSpan.FromMinutes(1)));
        Assert.False(limiter.TryAcquire("a", 1, TimeSpan.FromMinutes(1)));   // "a" is used up
        Assert.True(limiter.TryAcquire("b", 1, TimeSpan.FromMinutes(1)));    // "b" is not
    }

    // ----- 2) and 3) The real services -----

    // Purpose:       Builds the server's services with an in-memory database, the fake clock and one verified user,
    //                like the other service tests.
    // Precondition:  receives nothing.
    // Postcondition: returns the provider. The user is id 1, "lea@test.local".
    private static ServiceProvider CreateServices()
    {
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = TestSecrets.JwtKey, ["Security:Pepper"] = TestSecrets.Pepper })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton(config);
        // The name is chosen ONCE, outside the lambda - the lambda runs again for every scope, and a new name there would
        // give every scope its own, empty database (the users added below would never be found)
        string databaseName = Guid.NewGuid().ToString();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(databaseName));
        services.AddLogging();
        services.AddScoped<ClientInfo>();
        services.AddScoped<SecurityLog>();
        services.AddScoped<EmailSender>();     // no email server in tests: sending fails, and AuthService catches that
        services.AddScoped<TokenService>();
        services.AddScoped<AuthService>();
        services.AddScoped<ClassroomStoreService>();
        services.AddSingleton<TimeProvider>(new LoginThrottleTests.FakeClock());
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
    // Purpose:       Test - 3 reset requests in 15 minutes each make a new code; the 4th does not (but answers the same).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task The_fourth_reset_request_sends_no_new_code()
    {
        using var provider = CreateServices();

        // Purpose:       One "forgot password" request, and the code hash stored after it.
        // Precondition:  receives nothing.
        // Postcondition: returns the answer's message and the user's stored reset code hash.
        async Task<(string Message, string? Hash)> AskAsync()
        {
            using var scope = provider.CreateScope();
            scope.ServiceProvider.GetRequiredService<ClientInfo>().IpAddress = "10.0.0.1";
            var answer = await scope.ServiceProvider.GetRequiredService<AuthService>()
                .ForgotPasswordAsync(new ForgotPasswordRequest { Email = "lea@test.local" });
            var user = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync(u => u.Id == 1);
            return (answer.Message, user.ResetCodeHash);
        }

        // Three requests - each makes a NEW code (a new hash every time)
        var first = await AskAsync();
        var second = await AskAsync();
        var third = await AskAsync();
        Assert.NotEqual(first.Hash, second.Hash);
        Assert.NotEqual(second.Hash, third.Hash);

        // The 4th - the SAME answer as always, but the stored code did not change
        var fourth = await AskAsync();
        Assert.Equal(third.Message, fourth.Message);
        Assert.Equal(third.Hash, fourth.Hash);
    }

    [Fact]
    // Purpose:       Test - after 10 join attempts in 15 minutes, even the right code is refused.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task After_ten_join_attempts_even_the_right_code_is_refused()
    {
        using var provider = CreateServices();

        // A teacher (id 2) with one class whose code is "ABC234"
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Users.Add(new User { Id = 2, Username = "teacher", Email = "teacher@test.local", PasswordHash = "x", EmailVerified = true });
            db.Classrooms.Add(new ClassroomRecord { Id = Guid.NewGuid(), Name = "Networks", JoinCode = "ABC234", TeacherUserId = 2, CreatedAtUtc = DateTime.UtcNow });
            db.SaveChanges();
        }

        // Purpose:       One join attempt by user 1.
        // Precondition:  receives code - the code typed.
        // Postcondition: returns the answer.
        async Task<ClassroomResponseResult> JoinAsync(string code)
        {
            using var scope = provider.CreateScope();
            var answer = await scope.ServiceProvider.GetRequiredService<ClassroomStoreService>().JoinAsync(1, "lea@test.local", code);
            return new ClassroomResponseResult(answer.Success, answer.Message);
        }

        // 10 wrong codes - each refused as "no class has this code"
        for (int i = 0; i < 10; i++)
            Assert.False((await JoinAsync("ZZZ999")).Success);

        // The 11th - the RIGHT code, but refused by the limit
        var last = await JoinAsync("ABC234");
        Assert.False(last.Success);
        Assert.Contains("Too many join attempts", last.Message);
    }

    // The two values the join test needs from an answer
    private sealed record ClassroomResponseResult(bool Success, string Message);
}
