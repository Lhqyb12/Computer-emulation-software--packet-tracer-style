using System.Globalization;            // CultureInfo - numbers written the same way on every computer
using NetSim.Core.Common.Exceptions;   // DomainException
using NetSim.Core.Devices;             // NetworkDevice
using NetSim.Core.Networking;          // IPv4Address
using NetSim.Core.Dns;                 // DnsLookup, DnsLookupState (step 24)

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 20: one ping - a device asks another one "are you there?" a few times (4, like Windows), and writes what happened,
// line by line, like the Windows "ping" command:
//     Pinging 192.168.1.20:
//     Reply from 192.168.1.20: seq=1 time=1600ms TTL=128
//     Request timed out.
//     Packets: Sent = 4, Received = 3, Lost = 1 (25% loss)
// HOW IT MOVES ON: an attempt is sent only after the previous one was answered or timed out (at the next clock tick).
// The clock drives it (OnTick, every tick) - so a timeout is noticed even when nothing moves in the network; and the
// device's IP code tells it about answers (IpHandler.EchoReplyReceived).
// TIME: simulation time - it stands still while the simulation is paused, so a paused ping simply waits.
// The ping command of the command window (step 36) will use this same class.
// THREADS: used only on the thread that owns the network (the UI thread).
// "sealed" = no other class can be built on this one
public sealed class PingSession
{
    // How many attempts by default - 4, like Windows
    public const int DefaultCount = 4;

    // How long an attempt waits for its answer by default (simulation time). Windows waits 4 seconds, but here a frame
    // takes 0.4 s to cross ONE cable (slow, so it can be followed on screen) - 10 seconds leave room for a few switches
    // and an ARP question first
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly IpHandler _ip;              // the device's IP code - sends the questions, reports the answers
    private readonly ushort _identifier;         // which ping this is - the answers carry the same number
    private readonly int _count;                 // how many attempts
    private readonly TimeSpan _timeout;          // how long one attempt waits
    private readonly int? _ttl;                  // step 21: the TTL the questions start with, or null for the device's own
    private readonly List<string> _lines = [];   // what was written so far
    private readonly List<TimeSpan> _roundTrips = [];   // the round-trip time of every answer - for the summary
    private readonly DnsLookup? _lookup;  // step 24: the DNS question of a ping by name, or null for a ping by address
    private bool _begun;                       // step 24: true once the first attempt went out (or the ping ended)

    private IFrameSender? _sender;      // what puts frames on the cables (the engine) - set by Start
    private ushort _waitingSequence;    // the attempt that waits for its answer right now
    private TimeSpan? _waitingSince;    // when it was sent, or null when no attempt is waiting
    private bool _nextIsDue;            // true = the next attempt goes out at the next tick

    // Purpose:       Builds a ping (nothing is sent yet - see Start).
    // Precondition:  receives device - the device that pings; ip - its IP code; target - the address to ping;
    //                identifier - a number that tells this ping apart from others; count - how many attempts (1 to 100);
    //                timeout - how long an attempt waits (above 0), or null for DefaultTimeout; ttl - step 21: the TTL the
    //                questions start with (1 to 255), or null for the device's own (128 / 255) - a small one shows where a
    //                packet dies ("TTL expired in transit"); the ping command of step 36 will offer it.
    // Postcondition: returns nothing (a constructor). Throws ArgumentOutOfRangeException for a bad count or timeout.
    public PingSession(NetworkDevice device, IpHandler ip, IPv4Address target, ushort identifier, int count = DefaultCount,
        TimeSpan? timeout = null, int? ttl = null)
    {
        ArgumentNullException.ThrowIfNull(device);   // null is not allowed
        ArgumentNullException.ThrowIfNull(ip);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);         // at least one attempt
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 100);    // a sane upper limit

        Device = device;
        Target = target;
        _ip = ip;
        _identifier = identifier;
        _count = count;
        _timeout = timeout ?? DefaultTimeout;   // "??" = the default when none was given
        _ttl = ttl;

        // A TTL must fit the packet's field ("is { } t" = a TTL was given - keep it in "t")
        if (ttl is { } t && (t < 1 || t > Ipv4Packet.MaxTtl))
            throw new ArgumentOutOfRangeException(nameof(ttl), $"The ping TTL must be from 1 to {Ipv4Packet.MaxTtl}.");

        if (_timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "The ping timeout must be above 0.");
    }

    // The device that pings
    public NetworkDevice Device { get; }

    // The address it pings
    public IPv4Address Target { get; private set; }

    // Step 24: what to show as the target - the name when the ping was by name, otherwise the address
    public string TargetText => _lookup?.Name ?? Target.ToString();

    // What was written so far, line by line (a copy can't be changed from outside: IReadOnlyList)
    public IReadOnlyList<string> Lines => _lines;

    // How many attempts went out, and how many were answered
    public int Sent { get; private set; }
    public int Received { get; private set; }

    // true once the summary is written - nothing more happens
    public bool IsFinished { get; private set; }

    // Purpose:       Starts the ping: writes the first line and sends the first attempt.
    // Precondition:  receives sender - what puts frames on the cables (the engine); now - the simulation time.
    //                Called once.
    // Postcondition: returns nothing. Pinging the device's own address answers all attempts at once (nothing goes on a
    //                cable - like Windows). Throws DomainException, with a clear reason, when the target can't be reached
    //                at all (no connected port with an IP address, another network and no gateway); InvalidOperationException
    //                when called twice.
    public void Start(IFrameSender sender, TimeSpan now)
    {
        ArgumentNullException.ThrowIfNull(sender);   // null is not allowed
        if (_sender is not null || IsFinished)
            throw new InvalidOperationException("This ping has already started.");

        _sender = sender;

        // Step 24: a ping by name whose DNS answer has not come yet - it waits (OnTick goes on when the answer is in)
        if (_lookup is { IsDone: false } lookup)
        {
            _lines.Add($"Looking up {lookup.Name} (DNS)...");
            return;
        }

        // A ping by address (or a name already found / failed): the unreachable reason is THROWN, so nothing is shown
        BeginPinging(now, throwWhenUnreachable: true);
    }

    // Purpose:       Step 24 - another constructor for a ping BY NAME: the target address comes from the DNS lookup.
    // Precondition:  receives device; ip; lookup - the DNS question of the name (started by the device's DnsResolver);
    //                identifier; count; timeout; ttl - like the main constructor.
    // Postcondition: returns nothing (a constructor). ": this(...)" = run the main constructor first (the address is
    //                filled in when the lookup finds it).
    public PingSession(NetworkDevice device, IpHandler ip, DnsLookup lookup, ushort identifier, int count = DefaultCount,
        TimeSpan? timeout = null, int? ttl = null)
        : this(device, ip, default(IPv4Address), identifier, count, timeout, ttl)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        _lookup = lookup;
    }

    // Purpose:       Step 24 - starts the attempts (the old body of Start): for a ping by name, first takes the address
    //                from the DNS lookup - or writes why the name was not found and ends.
    // Precondition:  receives now; throwWhenUnreachable - true: an unreachable target throws (a ping by address - the
    //                service shows the reason as an error); false: it is written as a line (a ping by name, later).
    // Postcondition: returns nothing. The first attempt is on its way; or the ping ended (own address / not found /
    //                unreachable). Throws DomainException only when throwWhenUnreachable and the target can't be reached.
    private void BeginPinging(TimeSpan now, bool throwWhenUnreachable)
    {
        _begun = true;

        // A ping by name: the name must have been found
        if (_lookup is { } lookup)
        {
            if (lookup.State != DnsLookupState.Found)
            {
                _lines.Add(lookup.State == DnsLookupState.NotFound
                    ? $"Ping request could not find host {lookup.Name}. Please check the name and try again."
                    : $"Ping request could not find host {lookup.Name}: {lookup.Problem}");
                Finish();
                return;
            }

            Target = lookup.Address!.Value;
        }

        // The first line, like Windows: "Pinging 192.168.10.50:" or "Pinging grades.school [192.168.10.50]:"
        var heading = _lookup is null ? $"Pinging {Target}:" : $"Pinging {_lookup.Name} [{Target}]:";

        // Its own address - answered at once, inside the device ("time<1ms")
        if (IpHandler.IsOwnAddress(Device.Interfaces, Target))
        {
            _lines.Add(heading);
            for (var sequence = 1; sequence <= _count; sequence++)
            {
                Sent++;
                Received++;
                _roundTrips.Add(TimeSpan.Zero);
                _lines.Add($"Reply from {Target}: seq={sequence} {FormatReplyTime(TimeSpan.Zero)} TTL={_ip.InitialTtl}");
            }

            Finish();
            return;
        }

        // Can it reach the target at all? A ping by address throws with the reason (nothing was written or sent);
        // a ping by name writes it ("when" = catch it only in that case)
        try
        {
            _ip.Arp.ResolveNextHop(Device.Interfaces, Target);
        }
        catch (DomainException ex) when (!throwWhenUnreachable)
        {
            _lines.Add(heading);
            _lines.Add($"Could not send: {ex.Message}");
            Finish();
            return;
        }

        _lines.Add(heading);
        _ip.EchoReplyReceived += OnEchoReply;   // listen for the answers
        _ip.IcmpErrorReceived += OnIcmpError;   // step 21: and for "a router could not pass it on"
        SendNext(now);
    }

    // Purpose:       One tick of the clock: notices a timeout, or sends the next attempt when it is due.
    // Precondition:  receives now - the simulation time of the tick. On the thread that owns the network.
    // Postcondition: returns nothing. A waiting attempt older than the timeout was written as "Request timed out.";
    //                a due attempt was sent; after the last one, the summary was written.
    public void OnTick(TimeSpan now)
    {
        if (IsFinished || _sender is null)
            return;   // not started, or already done

        // Step 24: a ping by name still waiting for its DNS answer - go on once it is in
        if (!_begun)
        {
            if (_lookup is { IsDone: true })
                BeginPinging(now, throwWhenUnreachable: false);
            return;
        }

        // "is { } sentAt" = an attempt is waiting - keep its send time in "sentAt"
        if (_waitingSince is { } sentAt)
        {
            if (now - sentAt >= _timeout)
            {
                _lines.Add("Request timed out.");
                _waitingSince = null;
                AfterAttempt();
            }

            return;   // still waiting (or just timed out - the next one goes out at the next tick)
        }

        if (_nextIsDue)
            SendNext(now);
    }

    // Purpose:       Stops the ping before it is done (e.g. another project was opened).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - "Ping stopped." and the summary were written; nothing more happens.
    public void Cancel()
    {
        if (IsFinished)
            return;

        _lines.Add("Ping stopped.");
        Finish();
    }

    // Purpose:       Sends the next attempt (an echo request with the next sequence number).
    // Precondition:  receives now - the simulation time. Start was called.
    // Postcondition: returns nothing. The attempt is on its way (or waits for ARP) and waits for its answer; or, when it
    //                could not be sent at all (e.g. the cable was unplugged meanwhile), the reason was written and it
    //                counts as lost.
    private void SendNext(TimeSpan now)
    {
        _nextIsDue = false;
        Sent++;
        var sequence = (ushort)Sent;   // 1, 2, 3, 4. "(ushort)" = the message keeps it in 2 bytes

        try
        {
            _ip.Send(Device.Interfaces, Target, IcmpEchoMessage.CreateRequest(_identifier, sequence), now, _sender!, ttl: _ttl);
            _waitingSequence = sequence;
            _waitingSince = now;
        }
        catch (DomainException ex)
        {
            // Could not even leave the device - written, and counted as lost
            _lines.Add($"Could not send: {ex.Message}");
            AfterAttempt();
        }
    }

    // Purpose:       An echo reply reached the device - is it the answer this ping is waiting for?
    // Precondition:  receives sender (the IP code, not used); e - the answer's details. On the thread that owns the network.
    // Postcondition: returns nothing. The waited-for answer was written ("Reply from ...") with its round-trip time and
    //                TTL; any other answer (another ping's, or one that came too late) was ignored.
    private void OnEchoReply(object? sender, EchoReplyEventArgs e)
    {
        // Ours? Same ping, the attempt that waits now, from the address we pinged
        if (IsFinished || _waitingSince is not { } sentAt ||
            e.Message.Identifier != _identifier || e.Message.SequenceNumber != _waitingSequence || e.Source != Target)
            return;

        var roundTrip = e.ReceivedAt - sentAt;
        _roundTrips.Add(roundTrip);
        Received++;
        _lines.Add($"Reply from {e.Source}: seq={_waitingSequence} {FormatReplyTime(roundTrip)} TTL={e.Ttl}");

        _waitingSince = null;
        AfterAttempt();
    }

    // Purpose:       Step 21 - an ICMP error reached the device: a router could not pass one of its letters on. Was it
    //                about the attempt this ping is waiting for?
    // Precondition:  receives sender (the IP code, not used); e - the error's details. On the thread that owns the network.
    // Postcondition: returns nothing. An error about the waited-for attempt was written like Windows ("Reply from
    //                10.0.0.1: Destination net unreachable." / "...: TTL expired in transit.") and the attempt counts as
    //                LOST (Windows counts it as "received", which makes a failed ping look fine - we do not); any other
    //                error was ignored.
    private void OnIcmpError(object? sender, IcmpErrorEventArgs e)
    {
        // The failed letter is inside the error - was it OUR echo request, the attempt that waits now, to our target?
        if (IsFinished || _waitingSince is null ||
            e.Message.OriginalPacket.Payload is not IcmpEchoMessage echo ||
            echo.Identifier != _identifier || echo.SequenceNumber != _waitingSequence ||
            e.Message.OriginalPacket.Destination != Target)
            return;

        _lines.Add($"Reply from {e.Source}: {e.Message.PingText}");
        _waitingSince = null;
        AfterAttempt();
    }

    // Purpose:       After an attempt ended (answered, timed out, or could not be sent): the next one, or the end.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the next attempt is due at the next tick, or the summary was written.
    private void AfterAttempt()
    {
        if (Sent >= _count)
            Finish();
        else
            _nextIsDue = true;
    }

    // Purpose:       Ends the ping: stops listening and writes the summary.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - IsFinished is true; the summary lines were written.
    private void Finish()
    {
        IsFinished = true;
        _waitingSince = null;
        _nextIsDue = false;
        _ip.EchoReplyReceived -= OnEchoReply;   // no more answers are needed
        _ip.IcmpErrorReceived -= OnIcmpError;   // step 21

        var lost = Sent - Received;
        var lossPercent = Sent == 0 ? 0 : lost * 100 / Sent;   // whole percent, like Windows
        // Step 24: nothing was sent (a name that was not found) -> no summary, like Windows
        if (Sent == 0)
            return;

        _lines.Add($"Packets: Sent = {Sent}, Received = {Received}, Lost = {lost} ({lossPercent}% loss)");

        // The round-trip times - only when at least one answer came
        if (_roundTrips.Count > 0)
        {
            var average = TimeSpan.FromTicks((long)_roundTrips.Average(t => t.Ticks));
            _lines.Add($"Round trip times: Minimum = {FormatTime(_roundTrips.Min())}, Maximum = {FormatTime(_roundTrips.Max())}, Average = {FormatTime(average)}");
        }
    }

    // Purpose:       Writes a round-trip time in whole milliseconds, e.g. "1600ms" (for the summary).
    // Precondition:  receives time.
    // Postcondition: returns the text.
    private static string FormatTime(TimeSpan time) =>
        ((long)time.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + "ms";

    // Purpose:       Writes the time part of a "Reply from" line like Windows: "time=1600ms", or "time<1ms" for less than
    //                a millisecond.
    // Precondition:  receives time - the round trip.
    // Postcondition: returns the text.
    private static string FormatReplyTime(TimeSpan time) =>
        time < TimeSpan.FromMilliseconds(1) ? "time<1ms" : "time=" + FormatTime(time);
}
