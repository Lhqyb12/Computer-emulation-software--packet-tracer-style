using System.Collections.Concurrent;   // ConcurrentDictionary - a dictionary many threads may change at once (step 16.2)
using System.Net;                      // IPAddress and IPEndPoint (an address + a port)
using System.Net.Sockets;              // The Socket class and its settings (AddressFamily, SocketType, ProtocolType)
using Microsoft.Extensions.Options;    // IOptions<T> - the settings read from appsettings.json (step 16.2)


// The "folder" this class belongs to. Other files reach it with "using NetSim.Server.Networking"
namespace NetSim.Server.Networking;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Our own TCP server, written directly on the Socket class - no ASP.NET, no TcpListener.
// It listens on a port, accepts every client that connects, sets up an encrypted channel with it,
// and then answers that client's messages one after another until it disconnects
public class SocketServer
{
    // ----- Step 16.2: the settings, read once from appsettings.json (SocketServerOptions) -----

    // The address and the port the server listens on. Public, so the dashboard can show them
    public IPAddress ListenAddress { get; }
    public int Port { get; }

    // The most connections at the same time - from everyone together, and from one IP address
    public int MaxConnections { get; }
    public int MaxConnectionsPerIp { get; }

    // The time limits: for the encrypted handshake, and for each next message of a connected client
    private readonly TimeSpan _handshakeTimeout;
    private readonly TimeSpan _idleTimeout;

    // ----- Step 16.1: the server's own status, for the dashboard -----

    // Written by the accept loop (its own thread) and read by the dashboard (the UI thread).
    // "volatile" = this field is read and written by several threads: always read its newest value from memory,
    // never an old copy a CPU core may still hold
    private volatile bool _isListening;
    private volatile string? _failureMessage;

    // true while the server is accepting clients on its port
    public bool IsListening => _isListening;

    // Why the accept loop stopped by itself (e.g. "Port 9000 is already in use by another program"),
    // or null when it did not fail (still running, not started yet, or stopped normally on shutdown)
    public string? FailureMessage => _failureMessage;

    // ----- Step 16.2: counting the open connections -----

    // How many connections are open right now. Changed ONLY with Interlocked (see TryReserveConnection): the accept loop
    // adds to it while client threads subtract from it at the same moment, and a plain "+1" / "-1" from two threads
    // at once could lose one of them
    private int _activeConnections;

    // IP address -> how many connections it has open right now. A ConcurrentDictionary, because many client threads
    // change it at the same moment; a normal Dictionary could break if two threads changed it together
    private readonly ConcurrentDictionary<string, int> _connectionsPerIp = new();

    // How many connections are open right now (the dashboard shows it). "Volatile.Read" = read the newest value,
    // as written by any thread
    public int ActiveConnections => Volatile.Read(ref _activeConnections);

    // The logger: writes lines to the server's log (the console) so we can see what is happening.
    // "readonly" = set once in the constructor and never replaced afterwards
    private readonly ILogger<SocketServer> _logger;

    // The router: gets the text of a message, decides which action it asks for, and returns the answer
    private readonly MessageRouter _router;

    // Holds the server's RSA private key, needed for the handshake with every client
    private readonly ServerKeys _keys;

    // Purpose: Builds the socket server with the objects it needs, and reads its settings (step 16.2).
    // Input:   logger - writes to the log; router - answers messages; keys - holds the RSA private key;
    //          options - the "SocketServer" section of appsettings.json (or the defaults, when it is missing).
    // Output:  none (a constructor) - a new SocketServer.
    //          Throws InvalidOperationException with a clear message when a setting makes no sense (a bad address,
    //          a port out of range, a limit or a time of 0 or less) - so a typo in the file stops the server at
    //          start, instead of making it behave strangely later.
    // The constructor. We do not create these objects ourselves; dependency injection
    // creates them and passes them in when it builds the SocketServer
    public SocketServer(ILogger<SocketServer> logger, MessageRouter router, ServerKeys keys, IOptions<SocketServerOptions> options)
    {
        // Keep the three objects in the fields so the other methods can use them
        _logger = logger;
        _router = router;   // keep the message router
        _keys = keys;   // keep the server's RSA keys

        // The settings themselves. ".Value" = the SocketServerOptions object .NET filled from the file
        SocketServerOptions settings = options.Value;

        // The listen address must be a real IP address (e.g. "127.0.0.1" or "0.0.0.0")
        if (!IPAddress.TryParse(settings.ListenAddress, out IPAddress? address))
        {
            throw new InvalidOperationException(
                $"appsettings.json: SocketServer:ListenAddress '{settings.ListenAddress}' is not an IP address (use 127.0.0.1 or 0.0.0.0).");
        }

        // A TCP port is a number from 1 to 65535
        if (settings.Port is < 1 or > 65535)
        {
            throw new InvalidOperationException($"appsettings.json: SocketServer:Port must be between 1 and 65535 (it is {settings.Port}).");
        }

        // Every limit and every time must be above 0 - "0 connections" or "0 seconds" would block every client
        if (settings.MaxConnections < 1 || settings.MaxConnectionsPerIp < 1
            || settings.HandshakeTimeoutSeconds < 1 || settings.IdleTimeoutSeconds < 1)
        {
            throw new InvalidOperationException(
                "appsettings.json: SocketServer:MaxConnections, MaxConnectionsPerIp, HandshakeTimeoutSeconds and IdleTimeoutSeconds must all be 1 or more.");
        }

        // All good - keep them
        ListenAddress = address;
        Port = settings.Port;
        MaxConnections = settings.MaxConnections;
        MaxConnectionsPerIp = settings.MaxConnectionsPerIp;
        _handshakeTimeout = TimeSpan.FromSeconds(settings.HandshakeTimeoutSeconds);
        _idleTimeout = TimeSpan.FromSeconds(settings.IdleTimeoutSeconds);
    }


    // Purpose: Opens the listening socket (on the address and port from the settings) and accepts clients until the
    //          server shuts down.
    // Input:   stop - the signal that is raised when the server shuts down.
    // Output:  nothing (a Task that ends when the server stops or fails).
    // The main loop of the server: open the listening socket and accept clients forever.
    // stop = a signal that is raised when the server shuts down, and ends the waiting
    public async Task RunAsync(CancellationToken stop)
    {
        // Everything runs inside "try" so that an error is caught below instead of crashing the program
        try
        {
            // InterNetwork = IPv4, Stream + Tcp = a TCP socket (reliable, ordered stream of bytes).
            // "using var" = the socket is closed automatically when we leave this block
            using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

            // Bind: take the port on the address from the settings (step 16.2). 127.0.0.1 = only this computer can
            // connect; 0.0.0.0 = every address of this computer, so other computers can connect too
            listener.Bind(new IPEndPoint(ListenAddress, Port));

            // Listen: from now on the operating system accepts TCP connections on this port for us
            listener.Listen();

            // Write to the log that the server is up. {Address} and {Port} are replaced by their values
            _logger.LogInformation("Socket server listening on {Address}:{Port}", ListenAddress, Port);

            // Step 16.1: from here on the server really accepts clients - the dashboard shows it in green
            _isListening = true;



            // An endless loop: one round for every client that connects.
            // The only ways out are the two "catch" blocks below
            while (true)
            {
                // Accept: wait here until a client connects. The result is a NEW socket that
                // represents the connection with this one client; "listener" keeps listening
                Socket client = await listener.AcceptAsync(stop);

                // The client's address, without the port. "as IPEndPoint" = the general endpoint as an IP one (or null);
                // "?." = continue only if it is not null; "??" = "unknown" when there is no address
                string clientIp = (client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "unknown";

                // Step 16.2: is there room for one more connection - in total, and from this address?
                if (!TryReserveConnection(clientIp))
                {
                    // No room: close it at once, before the handshake (which costs the server an RSA decryption).
                    // Warning = the server is fine, but someone may be flooding it
                    _logger.LogWarning("Refused a connection from {Ip}: too many open connections", clientIp);
                    client.Dispose();
                    continue;   // back to waiting for the next client
                }

                // Write to the log who connected. RemoteEndPoint = the client's IP address and port
                _logger.LogInformation("Client connected from {Address}", client.RemoteEndPoint);

                // Handle this client in the background and go straight back to waiting for the next one.
                // "_ =" means: start it and do not wait for it to finish. Safe here (unlike in Program.cs before
                // step 16.1): HandleClientAsync catches every error itself and always frees its place (finally)
                _ = HandleClientAsync(client, clientIp, stop);

            }
        }
        // Thrown by AcceptAsync when the "stop" signal is raised
        catch (OperationCanceledException)
        {
            // The server is shutting down - this is the normal way out of the loop
        }
        // Any other error (for example, port 9000 is already taken by another program)
        catch (Exception ex)
        {
            // Step 16.1: remember WHY, in words an admin understands - the dashboard shows it in red.
            // "is SocketException { SocketErrorCode: ... }" = the error is a socket error, and its code is "address in use"
            _failureMessage = ex is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }
                ? $"Port {Port} is already in use by another program (is the server already running?)"
                : ex.Message;

            // Write the error, with its details, to the log. Critical = the server can't do its main job any more
            _logger.LogCritical(ex, "Socket server stopped because of an error");
        }
        // "finally" = runs whatever happened above: a normal stop, a failure, or anything else
        finally
        {
            // Step 16.1: not accepting clients any more
            _isListening = false;
        }

    }

    // Purpose: Runs the whole conversation with one client: the handshake, then a request/answer loop.
    // Input:   client - the socket of this client's connection; clientIp - its address (step 16.2);
    //          stop - the shutdown signal.
    // Output:  nothing (a Task that ends when the client disconnects, stays silent too long, or the connection fails).
    //          Always frees the client's place in the connection limits (step 16.2).
    // The whole conversation with one client: handshake, then read a message, answer it, and wait
    // for the next one, until the client disconnects
    private async Task HandleClientAsync(Socket client, string clientIp, CancellationToken stop)
    {
        // An error with this client is caught below, so it cannot hurt the other clients
        try
        {
            // "using" closes the socket when we leave this block, whatever happens inside
            using (client)
            {
                // Step 16.2: a time limit for the handshake. "CreateLinkedTokenSource(stop)" = a signal that is raised
                // EITHER when the server shuts down OR when its own timer runs out - whichever comes first
                using var handshakeLimit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                handshakeLimit.CancelAfter(_handshakeTimeout);

                // The handshake comes first: agree on a secret key for this connection.
                // Nothing else is accepted from a client before it.
                // "SecureChannel?" = the result is a channel, or null if the client left in the middle
                using SecureChannel? channel = await SecureChannel.AcceptAsync(client, _keys.PrivateKey, handshakeLimit.Token);

                // null = no channel was created
                if (channel is null)
                {
                    // Write it to the log and finish with this client
                    _logger.LogInformation("Client disconnected before the handshake finished");
                    return;   // stop here - nothing more to do
                }

                // The handshake succeeded: from here on everything is encrypted
                _logger.LogInformation("Secure channel established with {Address}", client.RemoteEndPoint);

                // An endless loop: one round for every message this client sends
                while (true)
                {
                    // Step 16.2: a fresh time limit for every message - the client has the idle time limit to send the next one
                    using var idleLimit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    idleLimit.CancelAfter(_idleTimeout);

                    // One whole message, already decrypted and checked. null = the client hung up
                    string? text = await channel.ReceiveAsync(idleLimit.Token);

                    // The client closed the connection
                    if (text is null)
                    {
                        // Write it to the log and leave the method; the "using" lines close everything
                        _logger.LogInformation("Client disconnected");
                        return;   // stop here - nothing more to do
                    }

                    // The router understands the message, runs the action and returns the answer
                    string reply = await _router.HandleAsync(text, clientIp);

                    // The answer goes back encrypted, under the same session key
                    await channel.SendAsync(reply, stop);
                }
            }
        }
        // The server is shutting down. "when (...)" = catch it here ONLY if the shutdown signal is what was raised
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Nothing to do - the server is closing every connection
        }
        // Step 16.2: any other cancel = one of this client's own timers ran out (handshake or idle)
        catch (OperationCanceledException)
        {
            // Information, not Warning: an idle client is normal; the server simply frees the place
            _logger.LogInformation("Closed the connection with {Ip}: no message in time", clientIp);
        }
        // Any other error: a broken connection, a message that failed its check, and so on
        catch (Exception ex)
        {
            // One broken connection must not take the whole server down.
            // Warning (not Error) because the server itself keeps running
            _logger.LogWarning(ex, "The connection with a client failed");
        }
        // "finally" = runs however the conversation ended (normally, by a timer, or by an error)
        finally
        {
            // Step 16.2: give this client's place back, so a new connection can use it
            ReleaseConnection(clientIp);
        }
    }

    // Purpose:       Takes one place for a new connection, if the limits allow it (step 16.2).
    // Precondition:  receives clientIp - the new client's address. Called only by the accept loop.
    // Postcondition: returns true when a place was taken (the caller MUST call ReleaseConnection when the connection
    //                ends); false when the server already has MaxConnections open, or this address has
    //                MaxConnectionsPerIp open - then nothing was taken.
    private bool TryReserveConnection(string clientIp)
    {
        // "Interlocked.Increment" = add 1 and read the result as ONE step that no other thread can cut into.
        // Client threads subtract (ReleaseConnection) at the same moment; with a plain "+1" two threads could both
        // read 5 and both write 6, and one connection would be lost from the count
        if (Interlocked.Increment(ref _activeConnections) > MaxConnections)
        {
            // Over the total limit - give the place back and refuse
            Interlocked.Decrement(ref _activeConnections);
            return false;
        }

        // One more for this address. "AddOrUpdate" = also ONE safe step: when the address is new its count becomes 1,
        // otherwise "count + 1" is written - and the new count is returned
        int forThisIp = _connectionsPerIp.AddOrUpdate(clientIp, 1, (_, count) => count + 1);

        // Over the limit of this address - give back both places and refuse
        if (forThisIp > MaxConnectionsPerIp)
        {
            ReleaseConnection(clientIp);
            return false;
        }

        // There is room
        return true;
    }

    // Purpose:       Gives back the place of a connection that ended (step 16.2).
    // Precondition:  receives clientIp - the address whose connection ended (a place for it was taken before).
    // Postcondition: returns nothing - the total count and this address's count are both 1 lower; an address that has
    //                no open connection any more is removed from the dictionary, so it never grows forever.
    private void ReleaseConnection(string clientIp)
    {
        // One less in total - again as one safe step
        Interlocked.Decrement(ref _activeConnections);

        // One less for this address ("0" is only used if the address is somehow missing)
        _connectionsPerIp.AddOrUpdate(clientIp, 0, (_, count) => count - 1);

        // Remove the address only if its count is exactly 0 right now. "TryRemove(key + value)" checks both in one
        // safe step: if another thread has just opened a new connection from it, the count is 1 and nothing is removed
        _connectionsPerIp.TryRemove(new KeyValuePair<string, int>(clientIp, 0));
    }
}
