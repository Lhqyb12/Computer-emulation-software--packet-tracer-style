using System.Buffers.Binary;                       // BinaryPrimitives - writes a number as 4 bytes, like a frame header
using System.Net;                                  // IPAddress, IPEndPoint
using System.Net.Sockets;                          // Socket - real TCP connections on this computer
using System.Text.Json;                            // JsonDocument - reads the router's answer
using Microsoft.EntityFrameworkCore;               // UseInMemoryDatabase
using Microsoft.Extensions.Configuration;          // ConfigurationBuilder - test settings in memory (no appsettings, no secrets)
using Microsoft.Extensions.DependencyInjection;    // ServiceCollection - the same DI the server uses
using Microsoft.Extensions.Logging;                // ILoggerFactory - the router creates its loggers from it
using NetSim.Server.Data;                          // AppDbContext
using NetSim.Server.Networking;                    // MessageRouter, MessageFraming
using NetSim.Server.Services;                      // SecurityLog, ClientInfo

namespace NetSim.Server.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 16.3: "the server does not fall because of one client". Two groups of tests:
//   1) MessageRouter - a broken, strange or hostile message gets a polite "no", never a crash, and is NOT counted as a
//      server error ("Internal server error" is kept for real bugs only).
//   2) MessageFraming - over REAL TCP sockets on this computer: a giant length header and a client that hangs up in the
//      middle of a message both end with a clear error for that one connection (SocketServer catches it and closes only
//      that connection - see HandleClientAsync).
public class ServerRobustnessTests
{
    // ----- 1) The message router -----

    // Purpose:       Builds a MessageRouter the way the server does, with an in-memory database.
    // Precondition:  receives nothing.
    // Postcondition: returns a router ready to handle messages. Its services never touch Neon.
    private static MessageRouter CreateRouter()
    {
        // The settings the services read. Only a test key for tokens (32+ characters) - no real secret, no email server
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = TestSecrets.JwtKey, ["Security:Pepper"] = TestSecrets.Pepper })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton(config);          // "whoever asks for IConfiguration gets these test settings"
        string databaseName = Guid.NewGuid().ToString();   // chosen once, so every scope of this router shares one database
        services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(databaseName));   // a fresh, empty database
        services.AddLogging();                  // the router writes its log lines here
        services.AddScoped<ClientInfo>();       // the client's address, set by the router for each request
        services.AddScoped<SecurityLog>();      // the security log
        services.AddScoped<AuthService>();      // the router asks for it before every message (sign-in, register...)
        services.AddScoped<EmailSender>();      // AuthService needs it (no email is sent in these tests)
        services.AddScoped<TokenService>();     // AuthService needs it
        services.AddSingleton(TimeProvider.System);   // step 16.4: LoginThrottle needs a clock
        services.AddSingleton<LoginThrottle>();       // step 16.4: AuthService needs it
        services.AddSingleton<RequestRateLimiter>();  // step 16.5: AuthService needs it too
        var provider = services.BuildServiceProvider();

        // The router itself, built by hand with the same two objects the server gives it
        return new MessageRouter(provider.GetRequiredService<IServiceScopeFactory>(), provider.GetRequiredService<ILoggerFactory>());
    }

    [Theory]
    [InlineData("this is not json")]                                          // not JSON at all
    [InlineData("{\"type\":\"login\"")]                                       // JSON cut in the middle
    [InlineData("null")]                                                      // the JSON word null
    [InlineData("[1,2,3]")]                                                   // a list instead of a message
    [InlineData("{\"type\":\"login\"}")]                                      // no data at all
    [InlineData("{\"type\":\"login\",\"data\":5}")]                           // data is a number, not an object
    [InlineData("{\"type\":null,\"data\":{}}")]                               // the type is null (step 16.3 fix)
    [InlineData("{\"data\":{}}")]                                             // no type at all
    [InlineData("{\"type\":\"no-such-type\",\"data\":{}}")]                   // a type the server does not know
    [InlineData("{\"type\":123,\"data\":{}}")]                                // the type is a number
    // Purpose:       Test - every broken message gets a refusal, never "Internal server error", and never throws.
    // Precondition:  receives message - one InlineData row.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_broken_message_is_refused_politely(string message)
    {
        var router = CreateRouter();

        // HandleAsync must never throw - if it did, the test would fail right here
        string answer = await router.HandleAsync(message, "127.0.0.1");

        // Read the answer: { "success": false, "message": "..." }
        using var json = JsonDocument.Parse(answer);
        bool success = json.RootElement.GetProperty("success").GetBoolean();
        string text = json.RootElement.GetProperty("message").GetString() ?? "";

        Assert.False(success);                                  // refused
        Assert.NotEqual("Internal server error.", text);        // as a bad message - NOT as a crash of the server
    }

    [Fact]
    // Purpose:       Test - a type of thousands of characters is refused and does not break anything.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_huge_message_type_is_refused()
    {
        var router = CreateRouter();
        string message = "{\"type\":\"" + new string('x', 100_000) + "\",\"data\":{}}";   // a type of 100,000 letters

        string answer = await router.HandleAsync(message, "127.0.0.1");

        using var json = JsonDocument.Parse(answer);
        Assert.False(json.RootElement.GetProperty("success").GetBoolean());
    }

    // ----- 2) Message framing, over real sockets -----

    // Purpose:       Opens a real TCP connection between two sockets on this computer (127.0.0.1, a free port).
    // Precondition:  receives nothing.
    // Postcondition: returns the two ends: "client" (sends) and "server" (receives). The caller disposes both.
    private static async Task<(Socket Client, Socket Server)> ConnectPairAsync()
    {
        // A listener on port 0 = "any free port" - the operating system picks one, so tests never clash with a real server
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen();

        // Connect to it, and accept the connection on the other side
        var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var connecting = client.ConnectAsync(listener.LocalEndPoint!);
        var server = await listener.AcceptAsync();
        await connecting;

        return (client, server);
    }

    [Fact]
    // Purpose:       Test - a normal message arrives whole (the control case for the two tests below).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_normal_frame_arrives_whole()
    {
        var (client, server) = await ConnectPairAsync();
        using (client) using (server)
        {
            byte[] body = [1, 2, 3, 4, 5];
            await MessageFraming.SendFrameAsync(client, body);

            byte[]? received = await MessageFraming.ReceiveFrameAsync(server);

            Assert.Equal(body, received);
        }
    }

    [Fact]
    // Purpose:       Test - a header that promises 2 GB is refused at once, before any memory is taken for it.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_giant_length_header_is_refused()
    {
        var (client, server) = await ConnectPairAsync();
        using (client) using (server)
        {
            // Only a 4-byte header that says "2,000,000,000 bytes follow" - an attacker's trick to make the server
            // allocate 2 GB. "BigEndian" = the same byte order MessageFraming uses
            byte[] header = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(header, 2_000_000_000);
            await client.SendAsync(header);

            // The receiver refuses it with InvalidDataException (SocketServer then closes only this connection)
            await Assert.ThrowsAsync<InvalidDataException>(() => MessageFraming.ReceiveFrameAsync(server));
        }
    }

    [Fact]
    // Purpose:       Test - a client that hangs up in the middle of a message gives a clear IOException.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public async Task A_client_that_hangs_up_mid_message_is_detected()
    {
        var (client, server) = await ConnectPairAsync();
        using (server)
        {
            // A header that promises 100 bytes, then only 10 of them, then the client disconnects
            byte[] header = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(header, 100);
            await client.SendAsync(header);
            await client.SendAsync(new byte[10]);
            client.Dispose();   // hang up

            // The receiver notices the missing 90 bytes (SocketServer then closes only this connection)
            await Assert.ThrowsAsync<IOException>(() => MessageFraming.ReceiveFrameAsync(server));
        }
    }
}
