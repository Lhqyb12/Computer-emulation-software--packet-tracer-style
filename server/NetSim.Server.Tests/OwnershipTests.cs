using System.Text.Json;                            // JsonDocument, JsonSerializer - build messages and read answers
using Microsoft.EntityFrameworkCore;                // UseInMemoryDatabase
using Microsoft.Extensions.Configuration;          // ConfigurationBuilder - test settings in memory
using Microsoft.Extensions.DependencyInjection;    // ServiceCollection - the same DI the server uses
using Microsoft.Extensions.Logging;                // ILoggerFactory - the router creates its loggers from it
using NetSim.Server.Data;                          // AppDbContext
using NetSim.Server.Models;                        // User, ClassroomRecord, ClassroomMemberRecord, ProjectRecord
using NetSim.Server.Networking;                    // MessageRouter
using NetSim.Server.Services;                      // the services the router needs

namespace NetSim.Server.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 16.7: "no admin account, and every action checks that you own what you touch". Through the real MessageRouter,
// with two users: Lea (who owns a project and teaches a class) and Dan (a student in her class). Dan tries to use what
// is Lea's - and must be refused every time, while Lea herself succeeds.
public class OwnershipTests
{
    private const string LeaEmail = "lea@test.local";   // the owner / teacher
    private const string DanEmail = "dan@test.local";   // another user, a student in Lea's class
    private const string Password = "Secret1!";         // both use the same password (it does not matter here)

    // Lea's project and Lea's class - fixed ids, so every test can name them
    private static readonly Guid LeaProjectId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid LeaClassId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    // Purpose:       Builds a router with every service it needs, an in-memory database, the two users, Lea's project,
    //                and Lea's class with Dan in it.
    // Precondition:  receives nothing.
    // Postcondition: returns the router and the provider (to look into the database).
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
        services.AddScoped<ProjectStoreService>();
        services.AddScoped<ClassroomStoreService>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<RequestRateLimiter>();
        var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            string hash = TestSecrets.LegacyHash(Password);
            db.Users.Add(new User { Id = 1, Username = "lea", Email = LeaEmail, PasswordHash = hash, EmailVerified = true });
            db.Users.Add(new User { Id = 2, Username = "dan", Email = DanEmail, PasswordHash = hash, EmailVerified = true });
            db.Projects.Add(new ProjectRecord { Id = LeaProjectId, OwnerUserId = 1, Name = "Lea's lab", CreatedAtUtc = DateTime.UtcNow, LastModifiedAtUtc = DateTime.UtcNow, SchemaVersion = 1 });
            db.Classrooms.Add(new ClassroomRecord { Id = LeaClassId, Name = "Networks", JoinCode = "ABC234", TeacherUserId = 1, CreatedAtUtc = DateTime.UtcNow });
            db.ClassroomMembers.Add(new ClassroomMemberRecord { ClassroomId = LeaClassId, UserId = 2, JoinedAtUtc = DateTime.UtcNow });
            db.SaveChanges();
        }

        var router = new MessageRouter(provider.GetRequiredService<IServiceScopeFactory>(), provider.GetRequiredService<ILoggerFactory>());
        return (router, provider);
    }

    // Purpose:       Sends one message through the router, like a client does.
    // Precondition:  receives router; type; data; token ("" when none).
    // Postcondition: returns the answer as a JSON document (the caller disposes it).
    private static async Task<JsonDocument> SendAsync(MessageRouter router, string type, object data, string token = "")
    {
        string message = JsonSerializer.Serialize(new { type, token, data }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return JsonDocument.Parse(await router.HandleAsync(message, "127.0.0.1"));
    }

    // Purpose:       Signs a user in and returns the token.
    // Precondition:  receives router; email.
    // Postcondition: returns the token (the test fails if the sign-in failed).
    private static async Task<string> SignInAsync(MessageRouter router, string email)
    {
        using var answer = await SendAsync(router, "login", new { email, password = Password });
        Assert.True(answer.RootElement.GetProperty("success").GetBoolean());
        return answer.RootElement.GetProperty("token").GetString()!;
    }

    // Purpose:       Reads "success" and "message" of an answer.
    // Precondition:  receives answer.
    // Postcondition: returns the two values.
    private static (bool Success, string Message) Read(JsonDocument answer) =>
        (answer.RootElement.GetProperty("success").GetBoolean(), answer.RootElement.GetProperty("message").GetString() ?? "");

    [Theory]
    [InlineData("get-users")]
    [InlineData("delete-user")]
    // Purpose:       Test - the old admin messages do not exist any more, even for a signed-in user.
    // Precondition:  receives type - the old message type.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task The_old_admin_messages_are_unknown(string type)
    {
        var (router, provider) = CreateServer();
        using (provider)
        {
            string token = await SignInAsync(router, LeaEmail);
            using var answer = await SendAsync(router, type, new { id = 2 }, token);

            var (success, message) = Read(answer);
            Assert.False(success);
            Assert.Equal("Unknown message type.", message);
        }
    }

    [Fact]
    // Purpose:       Test - Dan can't overwrite Lea's project by sending a "save-project" with its id.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task Another_user_cannot_overwrite_a_project_by_its_id()
    {
        var (router, provider) = CreateServer();
        using (provider)
        {
            string danToken = await SignInAsync(router, DanEmail);
            var project = new { id = LeaProjectId, name = "Taken over", createdAtUtc = DateTime.UtcNow, lastModifiedAtUtc = DateTime.UtcNow, schemaVersion = 1 };

            using (var answer = await SendAsync(router, "save-project", project, danToken))
                Assert.False(Read(answer).Success);

            // Lea's project still has her name, and still belongs to her
            using var scope = provider.CreateScope();
            var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Projects.SingleAsync(p => p.Id == LeaProjectId);
            Assert.Equal("Lea's lab", stored.Name);
            Assert.Equal(1, stored.OwnerUserId);
        }
    }

    [Fact]
    // Purpose:       Test - only the class's teacher may remove a student: Dan is refused, Lea succeeds.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task Only_the_teacher_can_remove_a_student()
    {
        var (router, provider) = CreateServer();
        using (provider)
        {
            var data = new { classroomId = LeaClassId, studentEmail = DanEmail };

            string danToken = await SignInAsync(router, DanEmail);
            using (var answer = await SendAsync(router, "remove-student", data, danToken))
                Assert.False(Read(answer).Success);   // a student can't remove anyone

            string leaToken = await SignInAsync(router, LeaEmail);
            using (var answer = await SendAsync(router, "remove-student", data, leaToken))
                Assert.True(Read(answer).Success);    // the teacher can
        }
    }

    [Fact]
    // Purpose:       Test - only the class's teacher may delete the class.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task Only_the_teacher_can_delete_the_class()
    {
        var (router, provider) = CreateServer();
        using (provider)
        {
            string danToken = await SignInAsync(router, DanEmail);
            using (var answer = await SendAsync(router, "delete-classroom", new { id = LeaClassId }, danToken))
                Assert.False(Read(answer).Success);

            // The class is still there
            using var scope = provider.CreateScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Classrooms.AnyAsync(c => c.Id == LeaClassId));
        }
    }
}
