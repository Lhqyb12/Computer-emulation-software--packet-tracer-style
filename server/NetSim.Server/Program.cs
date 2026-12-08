using Avalonia;                       // AppBuilder - starts the desktop window of the dashboard
using Microsoft.EntityFrameworkCore;  // UseNpgsql / AddDbContext - connects EF Core to the PostgreSQL database
using NetSim.Server.Dashboard;        // DashboardApp, DashboardLogStore, DashboardLoggerProvider
using NetSim.Server.Data;             // AppDbContext
using NetSim.Server.Networking;       // SocketServer, MessageRouter, ServerKeys
using NetSim.Server.Services;         // AuthService and the other services

// Purpose: The server's entry point (the generated Main): registers the services, seeds the first admin,
//          starts the socket server and the dashboard window, and shuts down when the window closes.
// Input:   args - the words typed after the program's name.
// Output:  nothing.
// "Top-level statements" (a C# 9+ feature): there's no explicit class Program with a static void Main here -
// the compiler generates that behind the scenes.
//
// Host.CreateApplicationBuilder builds the plain .NET "host": configuration (appsettings.json + user-secrets),
// logging and the DI container. It is what is left of the old WebApplication builder once the web server is
// taken out - no Kestrel, no HTTP, no controllers. All the communication with clients is our own SocketServer
var builder = Host.CreateApplicationBuilder(args);

// The Super Admin dashboard's log: one store object, created here by hand because two different places
// need the very same instance - the logging system writes into it, and the dashboard window reads from it.
// AddSingleton(logStore) puts it in the DI container so the dashboard can ask for it later.
// AddProvider plugs our provider into the logging system, next to the built-in Console one
var logStore = new DashboardLogStore();
builder.Services.AddSingleton(logStore);   // the dashboard's store - one for the whole server
builder.Logging.AddProvider(new DashboardLoggerProvider(logStore));   // every log line also goes to the dashboard

// Registers AppDbContext with the DI container as a "service" - every request that asks for AppDbContext
// (e.g. AuthService) gets an instance
// options.UseNpgsql(...) tells EF Core the provider is PostgreSQL (not SQL Server/SQLite etc.)
// GetConnectionString("Default") reads the "ConnectionStrings:Default" key from configuration - loaded from
// appsettings.json + user-secrets (in development) + environment variables, so the connection string
// (with the password!) never lives in the code/git at all
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default")));

// AddScoped: a new instance is created for every request (MessageRouter opens a scope per message).
// These have to be Scoped (not Singleton) because they depend on AppDbContext, which is itself Scoped -
// DbContext is not thread-safe, and a single instance of it must never be shared across concurrent requests
builder.Services.AddScoped<AuthService>();

// Step 16.4: the failed sign-in counter. Singleton = ONE for the whole server, so every request sees the same counts
// (a Scoped one would start from zero on every message, and would never lock anything).
// TimeProvider.System = the real clock; the tests give LoginThrottle a fake one
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LoginThrottle>();

// Step 16.5: "at most N times per window" for asking for codes and for joining classes - also ONE for the whole server
builder.Services.AddSingleton<RequestRateLimiter>();

builder.Services.AddScoped<EmailSender>();   // sends emails
builder.Services.AddScoped<TokenService>();   // makes and checks JWT tokens
builder.Services.AddScoped<UserService>();   // the admin's user list / delete
builder.Services.AddScoped<ProjectStoreService>();   // the users' projects in the database
builder.Services.AddScoped<NetworkStoreService>();   // step 14: the saved network of each project
builder.Services.AddScoped<ClassroomStoreService>();   // the classes and their students in the database


// ClientInfo holds the address of the client behind the current request; SecurityLog reads it
builder.Services.AddScoped<ClientInfo>();
builder.Services.AddScoped<SecurityLog>();   // writes security events

// Our own communication layer: one of each for the whole life of the server
builder.Services.AddSingleton<ServerKeys>();
builder.Services.AddSingleton<MessageRouter>();   // one router for the whole server
// Step 16.2: the "SocketServer" section of appsettings.json -> SocketServerOptions. SocketServer receives it in its
// constructor (IOptions<SocketServerOptions>). A setting missing from the file keeps its default value
builder.Services.Configure<SocketServerOptions>(builder.Configuration.GetSection(SocketServerOptions.SectionName));
builder.Services.AddSingleton<SocketServer>();   // one listening server for the whole program

// Fail at startup, with a clear message, rather than on the first login.
// "Jwt:Key" is the secret that signs the login tokens; without it no token can be created
if (string.IsNullOrWhiteSpace(builder.Configuration["Jwt:Key"]))
{
    throw new InvalidOperationException("Jwt:Key is not configured.");
}

// The "Build" step: everything registered above in builder.Services gets "locked in" to a ready-to-run app
var app = builder.Build();

// One-time (per startup) admin bootstrap: if an "AdminSeed:Email" is configured (via dotnet user-secrets,
// never committed to git), and that user exists in the DB and isn't already an Admin, promote them.
// This lets us create the very first Admin without ever touching the database by hand - just configuration.
string? adminSeedEmail = builder.Configuration["AdminSeed:Email"];

// Only if such an email is configured
if (!string.IsNullOrWhiteSpace(adminSeedEmail))
{
    // CreateScope is needed here because AppDbContext is Scoped (see the registration above) - it can only be
    // resolved from inside a scope, and outside of a request there is no scope automatically available,
    // so we create one manually just for this one-off startup task
    using var scope = app.Services.CreateScope();

    // Ask the scope for a database connection
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    // Find the user with that email. null = nobody registered with it yet
    var adminUser = await db.Users.FirstOrDefaultAsync(u => u.Email == adminSeedEmail);

    // The user exists and is not an admin yet
    if (adminUser is not null && adminUser.Role != "Admin")
    {
        // Promote them and save the change
        adminUser.Role = "Admin";
        await db.SaveChangesAsync();   // write the change to the database
    }
}

// Starts the host. StartAsync returns immediately, which leaves this thread free to continue
await app.StartAsync();

// Start our socket server. ApplicationStopping is the signal that fires when the server shuts down -
// it is what ends the server's Accept loop
var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();

// Ask the DI container for the one SocketServer (it is built now, together with its router and keys).
// Step 16.2: building it checks the settings in appsettings.json - a wrong value throws InvalidOperationException with
// a clear message. Show only that message (not a long technical "stack trace"), stop the host, and end the program
SocketServer socketServer;
try
{
    socketServer = app.Services.GetRequiredService<SocketServer>();
}
catch (InvalidOperationException ex)
{
    // Console.Error = the terminal's error stream. The message already says which setting is wrong and why
    Console.Error.WriteLine($"The server can't start: {ex.Message}");

    // Stop the host cleanly, and mark the program as failed (exit code 1 = "something went wrong")
    await app.StopAsync();
    Environment.ExitCode = 1;
    return;
}

// Start it in the background and KEEP its Task (step 16.1 - before, "_ =" threw it away, so nobody could ever know
// how it ended). The window shows its live status (SocketServer.IsListening / FailureMessage), and on shutdown we wait
// for it below, so the server closes its port cleanly before the program ends
Task socketServerTask = socketServer.RunAsync(lifetime.ApplicationStopping);

// The Super Admin window runs on its own thread, next to the socket server.
// A desktop UI on Windows needs an "STA" thread (the client gets this from [STAThread] on Main);
// here Main is async, so we create a dedicated thread and mark it STA ourselves
var uiThread = new Thread(() =>
{
    // The code this thread runs: build the dashboard application and show its window.
    // app.Services is passed in so the dashboard can reach the database and the log store
    AppBuilder.Configure(() => new DashboardApp(app.Services))
        .UsePlatformDetect()                      // choose the right drawing backend for this operating system
        .WithInterFont()                          // use the Inter font
        .LogToTrace()                             // send Avalonia's own log messages to the debug output
        .StartWithClassicDesktopLifetime(args);   // open the window and stay here until it is closed
});

// SetApartmentState exists only on Windows, so it is called only there
if (OperatingSystem.IsWindows())
{
    uiThread.SetApartmentState(ApartmentState.STA);
}

// Start running the thread
uiThread.Start();

// Join waits here until the window is closed - closing the window is what shuts the server down
uiThread.Join();

// Stop the host: this raises ApplicationStopping, which ends the socket server's loop
await app.StopAsync();

// Step 16.1: wait until the socket server's loop has really ended (it stops when ApplicationStopping is raised),
// so its listening socket is closed before the program exits
await socketServerTask;
