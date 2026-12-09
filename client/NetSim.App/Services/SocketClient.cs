using System;                        // TimeSpan, TimeoutException, OperationCanceledException
using System.Diagnostics;            // Stopwatch - measures how long a request takes
using System.IO;                     // IOException
using System.Net.Sockets;            // The Socket class and its settings, SocketException
using System.Security.Cryptography;  // RSA
using System.Threading;              // CancellationTokenSource - stops a wait when its time is up
using System.Threading.Tasks;        // Task, async/await, Task.Delay

// The "folder" this class belongs to. Other files reach it with "using NetSim.App.Services"
namespace NetSim.App.Services;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// One answer from the server, with how it went (step 15).
// "record" = a small class that only holds values; two records with the same values are equal.
// Text = the server's answer as JSON text; RoundTrip = how long the whole request took (connect + handshake + send
// + answer) - the "response time"; Attempts = how many tries it needed (1 = it worked the first time)
public sealed record SocketReply(string Text, TimeSpan RoundTrip, int Attempts);

// The client side of our own TCP communication, written directly on the Socket class.
// Every request opens a new connection: connect, do the handshake that sets up the encrypted
// channel, send one text, read one text back, and close.
// Step 15: every request now has a time limit, can be measured, and - when it is safe - can be tried again
public class SocketClient
{
    // Step 16.11: the server's address and port are no longer written here - they come from appsettings.json, through
    // ServerSettings (127.0.0.1:9000 when the file says nothing), so the server can run on another computer

    // Step 15: the longest we wait for the TCP connection itself. A server that is down usually refuses at once;
    // this limit is for a server (or a network) that does not answer at all
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    // Step 15: the longest a whole request may take, from the handshake to the answer. Without it, a stuck server
    // would make the client wait forever. "static readonly" = one shared value, set once, never replaced
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    // Step 15: how long to wait before the 2nd and the 3rd try - each wait longer than the one before ("backoff"),
    // so a busy server gets time to recover instead of being hit again at once.
    // Two waits = three tries in total
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1500)];

    // Purpose:       Sends one request ONCE and returns the server's answer (no retry).
    // Precondition:  receives text - the request as JSON text.
    // Postcondition: returns the server's answer as text. Throws TimeoutException when the server does not answer in time,
    //                or SocketException / IOException when it can't be reached or closes the connection.
    // Used by every request that must NOT be repeated by itself (login, register, joining a class...): if the answer was
    // lost on the way, repeating it could do it twice. The name and shape are the same as before step 15, so all the
    // code that already calls it keeps working - it just gets the time limit now
    public async Task<string> SendTextAsync(string text)
    {
        // Send it once, and hand back only the text
        var reply = await SendOnceAsync(text);
        return reply.Text;
    }

    // Purpose:       Sends one request, and tries again when the server can't be reached or does not answer in time (step 15).
    // Precondition:  receives text - the request as JSON text. Use it ONLY for a request that is safe to repeat
    //                ("idempotent") - e.g. saving a network: saving the same network twice gives the same result.
    // Postcondition: returns the answer, how long the successful try took, and how many tries it needed (1-3).
    //                Throws the last error when all three tries failed.
    public async Task<SocketReply> SendWithRetryAsync(string text)
    {
        // "for" = count the tries: attempt 1, 2, 3. RetryDelays.Length + 1 = 2 waits + 1 = 3 tries
        for (int attempt = 1; ; attempt++)
        {
            // "try" = run this; if it throws one of the errors below, the matching "catch" runs instead
            try
            {
                // One try. On success, return the answer and how many tries it took ("with" = a copy with Attempts changed)
                var reply = await SendOnceAsync(text);
                return reply with { Attempts = attempt };
            }
            // "when (...)" = catch the error ONLY while there are tries left; on the last try it is not caught here,
            // so it goes up to the caller. Only errors of "the server is not reachable right now" are tried again -
            // anything else (e.g. a broken key) would fail the same way every time
            catch (Exception ex) when (IsTemporary(ex) && attempt <= RetryDelays.Length)
            {
                // Wait before the next try: 0.5 s after the 1st try, 1.5 s after the 2nd ("[attempt - 1]" = arrays start at 0)
                await Task.Delay(RetryDelays[attempt - 1]);
            }
        }
    }

    // Purpose:       One whole request, with time limits and a stopwatch (step 15).
    // Precondition:  receives text - the request as JSON text.
    // Postcondition: returns the answer and how long it took (Attempts = 1). Throws TimeoutException when a time limit
    //                ran out, SocketException / IOException when the server can't be reached or closes the connection.
    private static async Task<SocketReply> SendOnceAsync(string text)
    {
        // Start measuring: from here until the answer arrives is the "response time"
        var stopwatch = Stopwatch.StartNew();

        // Same three settings as the server: IPv4, stream, TCP.
        // "using var" = the socket is closed automatically when the method ends
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        // Two "timers". A CancellationTokenSource "cancels" its token when its time is up, and every await that
        // received that token stops right away with an OperationCanceledException
        using var connectLimit = new CancellationTokenSource(ConnectTimeout);   // for the connection
        using var requestLimit = new CancellationTokenSource(RequestTimeout);   // for everything after it

        // "try" = run this; a time limit that ran out is turned into a clear TimeoutException in the "catch"
        try
        {
            // Connect: the TCP three-way handshake with the server happens here.
            // Step 16.11: to the address and port from the settings. The address may also be a computer's NAME - then
            // the operating system first asks DNS for its IP address. Stops after 5 seconds
            await socket.ConnectAsync(ServerSettings.Address, ServerSettings.Port, connectLimit.Token);

            // An empty RSA object. RSA is asymmetric encryption: a public key encrypts,
            // and only the matching private key (which stays on the server) can decrypt
            using RSA serverKey = RSA.Create();

            // Load the server's public key into it. The key is built into the client as PEM text
            // (see ServerPublicKey.cs)
            serverKey.ImportFromPem(ServerPublicKey.Pem);

            // The handshake: agree with the server on a secret key for this connection.
            // The result is a channel that encrypts everything sent and decrypts everything received
            using SecureChannel channel = await SecureChannel.ConnectAsync(socket, serverKey, requestLimit.Token);

            // From here on everything is encrypted: send the request
            await channel.SendAsync(text, requestLimit.Token);

            // Wait for the server's answer. "string?" = the answer, or null if the server closed the connection
            string? reply = await channel.ReceiveAsync(requestLimit.Token);

            // The server closed the connection without answering - throw, so the caller (or the retry) handles it
            if (reply is null)
            {
                throw new IOException("The server closed the connection without answering.");
            }

            // Stop measuring, and hand back the answer with the time it took
            stopwatch.Stop();
            return new SocketReply(reply, stopwatch.Elapsed, Attempts: 1);
        }
        catch (OperationCanceledException)
        {
            // One of the two timers ran out. "? :" = say which one, so the message is clear
            string what = connectLimit.IsCancellationRequested ? "connect to the server" : "get an answer from the server";
            throw new TimeoutException($"Could not {what} in time.");
        }
    }

    // Purpose:       Says whether an error means "the server is not reachable right now", so trying again may help.
    // Precondition:  receives ex - the error a try threw.
    // Postcondition: returns true for a time limit that ran out, a connection that was refused or dropped
    //                (SocketException) and a connection closed in the middle (IOException); false for anything else.
    // "is A or B or C" = is the error of one of these three kinds
    private static bool IsTemporary(Exception ex) => ex is TimeoutException or SocketException or IOException;
}