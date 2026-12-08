namespace NetSim.Server.Networking;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The settings of our socket server (step 16.2), read from the "SocketServer" section of appsettings.json.
// Whoever installs the server (e.g. at a school) can change them in that text file - no code, no rebuild, just a restart.
// Every value here is the DEFAULT, used when the file does not mention it - so the server works even with no section at all.
// ".NET reads the file by itself": Program.cs connects this class to the section (builder.Services.Configure<...>),
// and the matching names are filled in ("Port" in the file -> Port here)
public class SocketServerOptions
{
    // The name of the section in appsettings.json. "const" = a fixed text, written once and used in Program.cs
    public const string SectionName = "SocketServer";

    // Which address of this computer the server listens on.
    // "127.0.0.1" (default) = only programs on THIS computer can connect - safe while developing.
    // "0.0.0.0" = every address of this computer - needed when the server runs on its own computer and the clients on
    // other computers (step 56)
    public string ListenAddress { get; set; } = "127.0.0.1";

    // The TCP port the server listens on. The client must use the same port (step 16.11)
    public int Port { get; set; } = 9000;

    // The most connections the server keeps open at the same time, from everyone together.
    // One client opens one SHORT connection per request (about 0.1 s), so 100 open at once serves thousands of users
    public int MaxConnections { get; set; } = 100;

    // The most connections at the same time from ONE IP address. At a school, a whole class often reaches the server
    // from one address (its router - "NAT"), so an installer there may need to raise it
    public int MaxConnectionsPerIp { get; set; } = 20;

    // The longest a new client may take to finish the encrypted handshake (a real client needs under a second)
    public int HandshakeTimeoutSeconds { get; set; } = 10;

    // The longest the server waits for the next message of a connected client before it closes the connection
    public int IdleTimeoutSeconds { get; set; } = 30;
}
