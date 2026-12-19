using System.Text;              // StringBuilder
using NetSim.Core.Networking;   // NetworkInterface, IPv4Address
using NetSim.Core.Simulation;   // IFrameSender

namespace NetSim.Core.Tcp;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 25: ONE END of a TCP connection - "a phone call" between two programs (lessons 1-4):
//   1. OPEN - the three-way handshake: SYN -> SYN-ACK -> ACK.
//   2. DATA - the text is cut into segments of at most 200 characters (decision 3). ONE segment at a time (decision 2):
//      it is sent, and the next one waits for its ACK. Every character has a number (decision 1), so the receiver puts
//      them in order and throws away a copy it already has (and sends the ACK again).
//   3. A SEGMENT WITHOUT AN ACK is sent again after 3 seconds; after 3 tries the connection fails (decision 4).
//   4. CLOSE - each side sends FIN when IT finished sending, and the other side answers ACK. The side that closed first
//      waits a few seconds (TimeWait) before it forgets the connection - in case its last ACK got lost.
// The program that uses the connection (ITcpApplication) is told what happened.
// THREADS: used only on the thread that owns the network (the UI thread).
// "sealed" = no other class can be built on this one
public sealed class TcpConnection
{
    // How long a segment waits for its ACK before it is sent again (simulation time), and how many tries in all
    public static readonly TimeSpan RetransmitTimeout = TimeSpan.FromSeconds(3);
    public const int MaxAttempts = 3;

    // How long the side that closed first keeps the connection after the other side's FIN
    public static readonly TimeSpan TimeWaitLength = TimeSpan.FromSeconds(10);

    private readonly TcpHandler _tcp;                          // the device's TCP code - sends our segments
    private readonly IEnumerable<NetworkInterface> _ports;     // the device's ports - IP picks the way out
    private readonly ITcpApplication _application;             // the program that uses this connection
    private readonly StringBuilder _pending = new();           // text the program gave us that was not sent yet

    private uint _sendNext;               // the number our next NEW segment starts with
    private uint _receiveNext;            // the number we expect next from the other side
    private TcpSegment? _inFlight;        // the segment that waits for its ACK (SYN, SYN-ACK, data or FIN), or null
    private TimeSpan _inFlightSentAt;     // when it was last sent
    private int _attempts;                // how many times it was sent
    private string? _lastSendProblem;     // why the last send could not even leave the device, or null
    private bool _closeRequested;         // the program called Close - send FIN once all the text is acknowledged
    private bool _finSent;                // our FIN went out
    private TimeSpan _timeWaitSince;      // when TimeWait started
    private bool _endReported;            // the program was told the connection ended (only once)

    // Purpose:       Builds one end of a connection. "internal" = only the TCP code (TcpHandler) makes them.
    // Precondition:  receives tcp; ports - the device's ports; localAddress, localPort; remoteAddress, remotePort;
    //                initialSequence - the random number our counting starts from; application; state - SynSent (we
    //                call) or SynReceived (we answer).
    // Postcondition: returns nothing (a constructor) - nothing is sent yet (Open / Accept send the first segment).
    internal TcpConnection(TcpHandler tcp, IEnumerable<NetworkInterface> ports, IPv4Address localAddress, ushort localPort,
        IPv4Address remoteAddress, ushort remotePort, uint initialSequence, ITcpApplication application, TcpState state)
    {
        _tcp = tcp;
        _ports = ports;
        _application = application;
        LocalAddress = localAddress;
        LocalPort = localPort;
        RemoteAddress = remoteAddress;
        RemotePort = remotePort;
        _sendNext = initialSequence;
        State = state;
    }

    public IPv4Address LocalAddress { get; }     // our address in this connection
    public ushort LocalPort { get; }             // our port ("flat number")
    public IPv4Address RemoteAddress { get; }    // the other side's address
    public ushort RemotePort { get; }            // the other side's port

    // Where the connection stands
    public TcpState State { get; private set; }

    // Why it Failed, in a few words (null otherwise)
    public string? Problem { get; private set; }

    // How many data segments, and characters, arrived in order (copies are not counted)
    public int SegmentsReceived { get; private set; }
    public int CharactersReceived { get; private set; }

    // How many times a segment of ours had to be sent again (no ACK in time)
    public int Retransmissions { get; private set; }

    // true once the program has nothing more to expect: TimeWait, Closed or Failed
    public bool IsEnded => State is TcpState.TimeWait or TcpState.Closed or TcpState.Failed;

    // ----- Opening -----

    // Purpose:       The calling side: sends the SYN ("I want to open a connection"). "internal" = only TcpHandler.
    // Precondition:  receives now; sender. State is SynSent.
    // Postcondition: returns nothing - the SYN is on its way and waits for SYN-ACK.
    internal void Open(TimeSpan now, IFrameSender sender) => SendReliable(TcpFlags.Syn, string.Empty, now, sender);

    // Purpose:       The answering side: a SYN arrived - remembers its number and answers SYN-ACK.
    // Precondition:  receives syn - the SYN; now; sender. State is SynReceived.
    // Postcondition: returns nothing - the SYN-ACK is on its way and waits for the last ACK.
    internal void Accept(TcpSegment syn, TimeSpan now, IFrameSender sender)
    {
        _receiveNext = syn.SequenceNumber + 1;   // its SYN used one number - the next one is what we expect
        SendReliable(TcpFlags.Syn | TcpFlags.Ack, string.Empty, now, sender);
    }

    // ----- What the program does -----

    // Purpose:       The program sends text. It is cut into segments and sent one at a time.
    // Precondition:  receives data; now; sender. The connection is not closing yet.
    // Postcondition: returns nothing - the text is queued (and the first segment sent when the connection is open).
    //                Throws InvalidOperationException after Close or when the connection ended.
    public void Send(string data, TimeSpan now, IFrameSender sender)
    {
        ArgumentNullException.ThrowIfNull(data);   // null is not allowed

        if (_closeRequested || IsEnded || State is TcpState.FinWait or TcpState.LastAck)
            throw new InvalidOperationException("This connection does not send any more.");

        _pending.Append(data);
        SendNext(now, sender);
    }

    // Purpose:       The program finished sending: FIN goes out once all its text is acknowledged.
    // Precondition:  receives now; sender.
    // Postcondition: returns nothing. A connection that is still opening simply ends (Closed).
    public void Close(TimeSpan now, IFrameSender sender)
    {
        if (IsEnded || _closeRequested)
            return;

        if (State is TcpState.SynSent or TcpState.SynReceived)
        {
            End(TcpState.Closed, null);   // never opened - nothing to say goodbye to
            return;
        }

        _closeRequested = true;
        SendNext(now, sender);
    }

    // ----- What arrives -----

    // Purpose:       A segment of this connection arrived. "internal" = only TcpHandler passes them on.
    // Precondition:  receives segment; now; sender.
    // Postcondition: returns nothing - the numbers moved on, an ACK went back for data / FIN, the program was told,
    //                and the next segment of ours went out when it was its turn.
    internal void Receive(TcpSegment segment, TimeSpan now, IFrameSender sender)
    {
        if (State is TcpState.Closed or TcpState.Failed)
            return;

        // RST = "nobody here / stop": refused when we were calling, otherwise reset
        if (segment.IsRst)
        {
            End(TcpState.Failed, State == TcpState.SynSent
                ? $"Connection refused - nothing listens on port {RemotePort} at {RemoteAddress} (RST)."
                : $"{RemoteAddress} reset the connection (RST).");
            return;
        }

        switch (State)
        {
            // We called: the answer must be SYN-ACK that acknowledges our SYN
            case TcpState.SynSent:
                if (!segment.IsSyn || !segment.IsAck || segment.AcknowledgmentNumber != _sendNext)
                    return;

                _inFlight = null;                               // our SYN is acknowledged
                _receiveNext = segment.SequenceNumber + 1;      // its SYN used one number
                State = TcpState.Established;
                SendAck(now, sender);                           // the third message of the handshake
                _application.OnConnected(this, now, sender);
                SendNext(now, sender);
                return;

            // We answered: a second SYN = our SYN-ACK got lost -> send it again; the ACK of our SYN-ACK = open
            case TcpState.SynReceived:
                if (segment.IsSyn && !segment.IsAck)
                {
                    Resend(now, sender, countAsRetry: false);
                    return;
                }

                if (!segment.IsAck || segment.AcknowledgmentNumber != _sendNext)
                    return;

                _inFlight = null;
                State = TcpState.Established;
                _application.OnConnected(this, now, sender);
                break;   // the same segment may already carry data (the request) - go on below

            // Open or closing: a SYN-ACK again = our third ACK got lost -> acknowledge it again
            default:
                if (segment.IsSyn)
                {
                    SendAck(now, sender);
                    return;
                }

                break;
        }

        // 1. The ACK part: does it acknowledge the segment that waits?
        if (segment.IsAck && _inFlight is not null && segment.AcknowledgmentNumber == _sendNext)
        {
            var finAcknowledged = _inFlight.IsFin;
            _inFlight = null;

            if (finAcknowledged && State == TcpState.LastAck)
            {
                End(TcpState.Closed, null);   // both said goodbye, and ours was heard - done
                return;
            }
        }

        // 2. The data / FIN part
        if (segment.Data.Length > 0 || segment.IsFin)
            ReceiveContent(segment, now, sender);

        // 3. Our turn to send the next piece?
        SendNext(now, sender);
    }

    // Purpose:       Handles the characters and the FIN of an arrived segment.
    // Precondition:  receives segment - it carries data and / or FIN; now; sender.
    // Postcondition: returns nothing - in order: taken and acknowledged, the program told; a copy (an old number): only
    //                acknowledged again; a later number: ignored (with one segment at a time it does not happen).
    private void ReceiveContent(TcpSegment segment, TimeSpan now, IFrameSender sender)
    {
        // Not the number we expect -> do not take it; tell the other side again what we expect
        if (segment.SequenceNumber != _receiveNext)
        {
            SendAck(now, sender);
            return;
        }

        // In TimeWait nothing new is taken (only old FINs, answered above)
        if (State == TcpState.TimeWait)
            return;

        var data = segment.Data;
        _receiveNext += segment.Length;   // its characters (+1 for a FIN)
        if (data.Length > 0)
        {
            SegmentsReceived++;
            CharactersReceived += data.Length;
        }

        SendAck(now, sender);   // "I received everything before _receiveNext" - before the program reacts

        if (data.Length > 0)
            _application.OnDataReceived(this, data, now, sender);

        if (!segment.IsFin || IsEnded)
            return;

        // The other side finished sending
        if (State == TcpState.FinWait)
        {
            // We said goodbye first: once ours is acknowledged, wait a little and forget; otherwise wait for that ACK
            if (_inFlight is null)
                EnterTimeWait(now);
            else
                State = TcpState.LastAck;
        }
        else
        {
            State = TcpState.CloseWait;
            _application.OnPeerFinished(this, now, sender);
        }
    }

    // ----- The clock -----

    // Purpose:       One tick of the clock: a segment without an ACK for 3 seconds is sent again (or the connection
    //                fails after 3 tries); TimeWait ends after 10 seconds. "internal" = TcpHandler ticks them.
    // Precondition:  receives now; sender.
    // Postcondition: returns nothing.
    internal void OnTick(TimeSpan now, IFrameSender sender)
    {
        if (State == TcpState.TimeWait)
        {
            if (now - _timeWaitSince >= TimeWaitLength)
                State = TcpState.Closed;
            return;
        }

        if (_inFlight is null || IsEnded || now - _inFlightSentAt < RetransmitTimeout)
            return;

        if (_attempts >= MaxAttempts)
        {
            End(TcpState.Failed, _lastSendProblem is not null
                ? $"{RemoteAddress} can't be reached: {_lastSendProblem}"
                : $"{RemoteAddress} did not answer - gave up after {MaxAttempts} tries.");
            return;
        }

        Resend(now, sender, countAsRetry: true);
    }

    // Purpose:       Says in one line where the connection stands - like a line of "netstat".
    // Precondition:  receives nothing.
    // Postcondition: returns e.g. "192.168.10.11:50000 -> 192.168.10.50:80  Established".
    public string Describe() => $"{LocalAddress}:{LocalPort} -> {RemoteAddress}:{RemotePort}  {State}";

    // ----- Inside helpers -----

    // Purpose:       Sends the next piece when it is its turn: the next segment of text, or - when all the text is
    //                acknowledged and the program closed - the FIN.
    // Precondition:  receives now; sender.
    // Postcondition: returns nothing - at most one segment waits for its ACK.
    private void SendNext(TimeSpan now, IFrameSender sender)
    {
        if (_inFlight is not null || State is not (TcpState.Established or TcpState.CloseWait))
            return;

        // Text waits -> the next piece of at most 200 characters
        if (_pending.Length > 0)
        {
            var length = Math.Min(TcpSegment.MaxData, _pending.Length);
            var piece = _pending.ToString(0, length);
            _pending.Remove(0, length);
            SendReliable(TcpFlags.Ack, piece, now, sender);
            return;
        }

        // Nothing more to send, and the program closed -> FIN ("I finished sending")
        if (_closeRequested && !_finSent)
        {
            _finSent = true;
            State = State == TcpState.CloseWait ? TcpState.LastAck : TcpState.FinWait;
            SendReliable(TcpFlags.Fin | TcpFlags.Ack, string.Empty, now, sender);
        }
    }

    // Purpose:       Sends a segment that must be acknowledged (SYN, SYN-ACK, data, FIN) - it waits in _inFlight.
    // Precondition:  receives flags; data; now; sender. No other segment waits.
    // Postcondition: returns nothing - the segment went out (or could not leave - the clock tries again).
    private void SendReliable(TcpFlags flags, string data, TimeSpan now, IFrameSender sender)
    {
        var segment = Build(flags, data);
        _sendNext += segment.Length;   // the numbers it uses are taken
        _inFlight = segment;
        _attempts = 1;
        _inFlightSentAt = now;
        _lastSendProblem = _tcp.Transmit(this, _ports, segment, now, sender);
    }

    // Purpose:       Sends the waiting segment again.
    // Precondition:  receives now; sender; countAsRetry - true when the clock ran out (counts as a try).
    // Postcondition: returns nothing.
    private void Resend(TimeSpan now, IFrameSender sender, bool countAsRetry)
    {
        if (_inFlight is null)
            return;

        if (countAsRetry)
        {
            _attempts++;
            Retransmissions++;
        }

        _inFlightSentAt = now;
        _lastSendProblem = _tcp.Transmit(this, _ports, _inFlight, now, sender);
    }

    // Purpose:       Sends a plain ACK: "I received everything before _receiveNext". An ACK itself is never acknowledged.
    // Precondition:  receives now; sender.
    // Postcondition: returns nothing.
    private void SendAck(TimeSpan now, IFrameSender sender) =>
        _tcp.Transmit(this, _ports, Build(TcpFlags.Ack, string.Empty), now, sender);

    // Purpose:       Builds a segment of this connection with the current numbers.
    // Precondition:  receives flags; data.
    // Postcondition: returns the segment (the ACK number only when the ACK flag is on).
    private TcpSegment Build(TcpFlags flags, string data) =>
        new(LocalPort, RemotePort, _sendNext, flags.HasFlag(TcpFlags.Ack) ? _receiveNext : 0, flags, data);

    // Purpose:       Starts TimeWait - the connection is over for the program, but old FINs are still answered.
    // Precondition:  receives now.
    // Postcondition: returns nothing.
    private void EnterTimeWait(TimeSpan now)
    {
        _timeWaitSince = now;
        End(TcpState.TimeWait, null);
    }

    // Purpose:       Ends the connection and tells the program (once).
    // Precondition:  receives state - TimeWait, Closed or Failed; problem - why it failed, or null.
    // Postcondition: returns nothing - nothing waits for an ACK any more.
    private void End(TcpState state, string? problem)
    {
        State = state;
        Problem = problem;
        _inFlight = null;

        if (_endReported)
            return;

        _endReported = true;
        _application.OnEnded(this);
    }
}
