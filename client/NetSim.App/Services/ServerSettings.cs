using System;                               // AppContext, Lazy<T>
using Microsoft.Extensions.Configuration;   // ConfigurationBuilder, AddJsonFile - reads appsettings.json

// The "folder" this class belongs to. Other files reach it with "using NetSim.App.Services"
namespace NetSim.App.Services;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 16.11: WHERE the server is - read from the client's appsettings.json, instead of 127.0.0.1 written in the code.
// This is what lets the server run on a computer of its own (step 56): on the client's computer, write the server's
// address in the file, e.g.
//   { "Server": { "Address": "192.168.1.20", "Port": 9000 } }
// The file sits next to the program (it is copied there on every build). A missing file, a missing value or a broken
// one falls back to the defaults - this computer (127.0.0.1) and port 9000 - so the client always starts.
// "static class" = no objects - just ServerSettings.Address / ServerSettings.Port
public static class ServerSettings
{
    // The defaults: the server on this same computer, on the port the server listens on by default
    public const string DefaultAddress = "127.0.0.1";
    public const int DefaultPort = 9000;

    // The two values, read from the file ONCE, the first time someone asks for them.
    // "Lazy" = run Load only on first use, and then remember the result (it is also safe when two threads ask at once -
    // the autosave thread and the UI thread both send requests)
    private static readonly Lazy<(string Address, int Port)> Values = new(Load);

    // The server's address: an IP address ("192.168.1.20") or a computer name ("netsim-server" - then DNS finds its IP)
    public static string Address => Values.Value.Address;

    // The server's TCP port - the same number as SocketServer:Port in the SERVER's appsettings.json
    public static int Port => Values.Value.Port;

    // Purpose:       Reads the address and the port from appsettings.json next to the program.
    // Precondition:  receives nothing.
    // Postcondition: returns the two values; the defaults for anything missing or broken. Never throws.
    private static (string Address, int Port) Load()
    {
        try
        {
            // The settings file next to the program. AppContext.BaseDirectory = the folder the program runs from.
            // "optional: true" = no file is fine (then only the defaults are used)
            IConfiguration config = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true)
                .Build();

            // The address: the file's value, or the default when it is missing or empty
            string? address = config["Server:Address"];
            if (string.IsNullOrWhiteSpace(address))
                address = DefaultAddress;

            // The port: the file's value when it is a real port number (1-65535), otherwise the default
            int port = int.TryParse(config["Server:Port"], out int value) && value is >= 1 and <= 65535 ? value : DefaultPort;

            return (address.Trim(), port);
        }
        catch (Exception)
        {
            // The file exists but is not valid JSON - start with the defaults instead of not starting at all
            return (DefaultAddress, DefaultPort);
        }
    }
}
