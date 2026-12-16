using NetSim.Core.Networking;   // NetworkInterface, Connection, ConnectionState

namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 17: the simulation engine - it moves frames through the network.
//
// HOW IT WORKS:
//   - A device sends a frame out of a port (Send). If the port is on, has a cable, and the cable's link is up, the frame
//     goes into the "in transit" queue - it is now ON the cable. Otherwise it is dropped, with the reason.
//   - 🧵 A CLOCK runs on its own thread. Every tick it takes the frames that have reached the end of their cable out of
//     the queue, and hands each one to the device at the other end (NetworkDevice.ReceiveFrame - 🧩 every kind of device
//     decides for itself). A device may send the frame on (a switch), which puts it back into the queue for the next tick.
//
// TWO THREADS, AND WHY IT IS SAFE:
//   - The queue is used by two threads: the UI thread ADDS frames (Send), and the clock thread TAKES them out (Tick).
//     This is the classic "producer-consumer" pattern, so every touch of the queue is inside lock (_queueLock): only one
//     thread at a time may change it.
//   - The NETWORK (devices, ports, cables) belongs to the UI thread - the user changes it there. If the clock thread read
//     it in the middle of a change, it could see half a change. So the clock thread does NOT handle the frames itself:
//     it hands the work to the UI thread (_runOnOwnerThread - in the app, Avalonia's Dispatcher.Post), exactly like the
//     autosave does (step 15). The clock thread does the timing and the queue; the UI thread touches the network.
//
// "sealed" = no other class can be built on this one; "IDisposable" = Dispose stops the clock thread;
// "IFrameSender" (step 20) = it can put a frame on a cable - the IP code sends the start of a ping through it
public sealed class SimulationEngine : IDisposable, IFrameSender
{
    // How long one tick lasts by default: a frame takes one tick to cross a cable. 400 ms is slow enough to follow on
    // screen, and fast enough not to be boring. (The animation of step 26 will let the user change the speed)
    public static readonly TimeSpan DefaultTickInterval = TimeSpan.FromMilliseconds(400);

    // The most devices one frame may pass through. A real Ethernet frame has no such counter - real networks avoid loops
    // with a protocol (STP). Here, two switches connected by two cables would pass a broadcast round and round forever,
    // so a frame that has been handed on this many times is dropped as "a loop"
    public const int MaxHops = 64;

    // The most frames that may be on the cables at the same time - a safety limit, so a loop or a flood can't fill memory
    public const int MaxFramesInTransit = 10_000;

    // One frame on a cable: where it left, on which cable, when it arrives, and how many devices it passed so far
    private sealed record FrameInTransit(NetworkInterface FromPort, Connection Cable, EthernetFrame Frame, long ArrivalTick, int Hops);

    // The frames on the cables right now - the SHARED queue. Touched ONLY inside lock (_queueLock)
    private readonly List<FrameInTransit> _inTransit = [];

    // The "key" of the queue: lock (_queueLock) = only one thread at a time may run the code inside
    private readonly object _queueLock = new();

    // The number of the current tick. Changed only inside lock (_queueLock)
    private long _currentTick;

    // How to run a piece of code on the thread that owns the network (the UI thread in the app; at once in the tests)
    private readonly Action<Action> _runOnOwnerThread;

    // How long one tick lasts
    private readonly TimeSpan _tickInterval;

    // "Running" switch: set = the clock ticks; reset = paused. A ManualResetEventSlim can also be WAITED on - the clock
    // thread sleeps on it while paused, instead of spinning
    private readonly ManualResetEventSlim _running = new(false);

    // "Stop" signal for the clock thread (Dispose). Cancel() wakes it at once, and it ends
    private readonly CancellationTokenSource _stop = new();

    // The clock thread itself, or null before the first Start
    private Thread? _clockThread;

    // Purpose:       Builds the engine (the clock is NOT started yet - see Start).
    // Precondition:  receives runOnOwnerThread - how to run work on the thread that owns the network (in the app:
    //                action => Dispatcher.UIThread.Post(action); in the tests: action => action(), to run it at once);
    //                tickInterval - how long one tick lasts (DefaultTickInterval when not given).
    // Postcondition: returns nothing (a constructor).
    public SimulationEngine(Action<Action> runOnOwnerThread, TimeSpan? tickInterval = null)
    {
        ArgumentNullException.ThrowIfNull(runOnOwnerThread);   // null is not allowed
        _runOnOwnerThread = runOnOwnerThread;                   // keep it
        _tickInterval = tickInterval ?? DefaultTickInterval;    // "??" = the default when none was given
    }

    // Raised (always on the owner / UI thread) when a frame went out of a port onto a cable
    public event EventHandler<SimulationEventArgs>? FrameSent;

    // Raised (on the owner thread) when a device took a frame - it reached its goal
    public event EventHandler<SimulationEventArgs>? FrameAccepted;

    // Raised (on the owner thread) when a frame was dropped - Reason says why
    public event EventHandler<SimulationEventArgs>? FrameDropped;

    // Step 20: raised after EVERY tick, with the simulation time of that tick - on the owner (UI) thread, after the frames
    // of the tick were handled. A ping uses it to notice that an answer is late (a timeout) even when nothing moves
    public event EventHandler<TimeSpan>? Ticked;

    // true while the clock is ticking (false = paused, or never started)
    public bool IsRunning => _running.IsSet;

    // How many frames are on the cables right now (read under the lock, because the clock thread changes the queue)
    public int FramesInTransit
    {
        get
        {
            lock (_queueLock)
            {
                return _inTransit.Count;
            }
        }
    }

    // Step 18: the simulation time - how long the clock has been running (ticks x tick length). It stands still while the
    // simulation is paused. Read under the lock, because the clock thread changes the tick counter
    public TimeSpan SimulationTime
    {
        get
        {
            lock (_queueLock)
            {
                return _tickInterval * _currentTick;
            }
        }
    }

    // Purpose:       Starts the clock (or lets a paused clock go on).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the clock thread exists and ticks every _tickInterval.
    public void Start()
    {
        // The first Start creates the clock thread.
        // IsBackground = true: it never keeps the program alive. Name = how it appears in the debugger's thread list
        if (_clockThread is null)
        {
            _clockThread = new Thread(RunClock) { IsBackground = true, Name = "NetSim simulation clock" };
            _clockThread.Start();
        }

        // "Set" = turn the running switch on - a paused clock thread wakes and ticks again
        _running.Set();
    }

    // Purpose:       Pauses the clock. Frames on the cables stay where they are, and go on at the next Start.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - no more ticks until Start.
    public void Pause() => _running.Reset();   // "Reset" = turn the running switch off

    // Purpose:       Sends a frame out of a port - the way every frame enters the network (a device starting a message).
    // Precondition:  receives outPort - the port to send from; frame - the frame. Called on the owner (UI) thread.
    // Postcondition: returns nothing - the frame is on the cable (FrameSent), or was dropped with the reason (FrameDropped).
    public void Send(NetworkInterface outPort, EthernetFrame frame)
    {
        ArgumentNullException.ThrowIfNull(outPort);   // null is not allowed
        ArgumentNullException.ThrowIfNull(frame);
        SendCore(outPort, frame, hops: 0);            // a new message has passed no devices yet
    }

    // Purpose:       One tick of the clock: every frame that reached the end of its cable is handed to the device there.
    // Precondition:  receives nothing. Called by the clock thread - or directly by the tests, to move time step by step.
    // Postcondition: returns nothing. The tick counter went up by 1; the frames due now are out of the queue, and their
    //                handling was handed to the owner thread, followed by Ticked (step 20) - in the tests it has already
    //                run when Tick returns.
    public void Tick()
    {
        // The frames that arrive in this tick - taken out of the shared queue under the lock
        List<FrameInTransit> arriving;
        TimeSpan now;   // step 18: the simulation time of this tick - handed to the devices with the frames
        lock (_queueLock)
        {
            _currentTick++;                                                        // time moves on
            now = _tickInterval * _currentTick;                                    // step 18: what time it is now
            arriving = _inTransit.Where(f => f.ArrivalTick <= _currentTick).ToList();   // the ones due now
            _inTransit.RemoveAll(f => f.ArrivalTick <= _currentTick);              // off the cables
        }

        // Nothing arrives and nobody listens to Ticked - nothing more to do (and no work handed to the UI thread for nothing)
        if (arriving.Count == 0 && Ticked is null)
            return;

        // Hand the handling to the owner thread - only it may touch the network (see the class comment)
        _runOnOwnerThread(() =>
        {
            foreach (var frame in arriving)
            {
                Deliver(frame, now);
            }

            // Step 20: the tick is done - tell whoever listens (e.g. a ping waiting for an answer). "?." = only when someone does
            Ticked?.Invoke(this, now);
        });
    }

    // Purpose:       Takes every frame off the cables (e.g. when another project is opened - its frames mean nothing now).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the queue is empty.
    public void Clear()
    {
        lock (_queueLock)
        {
            _inTransit.Clear();
        }
    }

    // Purpose:       Stops the clock thread for good (the DI scope calls it on sign-out).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the stop signal is set; the clock thread wakes and ends by itself.
    // No Join (waiting for the thread) and no _stop.Dispose() - the same two reasons as in the autosave (step 15): the clock
    // thread may be handing work to the UI thread at this very moment, and it may still read _stop once on its way out
    public void Dispose()
    {
        _stop.Cancel();   // wake it and tell it to end
    }

    // ----- The inside of the engine -----

    // Purpose:       The body of the clock thread: wait while paused, then tick every _tickInterval - until stopped.
    // Precondition:  receives nothing. Runs ONLY on the clock thread (started by Start).
    // Postcondition: returns nothing - it ends when Dispose cancels _stop.
    private void RunClock()
    {
        // The two things the clock waits for: "stop" (end) and "running" (go on)
        WaitHandle[] stopOrRunning = [_stop.Token.WaitHandle, _running.WaitHandle];

        while (true)
        {
            // While paused, sleep until running or stopped. "WaitAny" returns the index of the one that woke it: 0 = stop
            if (WaitHandle.WaitAny(stopOrRunning) == 0)
                return;

            // Wait one tick; wake at once if stopped. "WaitOne" returns true when the stop signal woke it
            if (_stop.Token.WaitHandle.WaitOne(_tickInterval))
                return;

            // Paused during the wait - do not tick (go back to sleeping on the "running" switch)
            if (!_running.IsSet)
                continue;

            // One tick. "try" = an error in one tick must never kill the clock thread (that would close the whole program)
            try
            {
                Tick();
            }
            catch (Exception)
            {
                // Nothing to do here - the next tick simply goes on
            }
        }
    }

    // Purpose:       Puts a frame on the cable of a port, after checking it can really go out.
    // Precondition:  receives outPort - a port, or (step 22.2) a subinterface: then the frame leaves its physical port with
    //                the subinterface's VLAN tag; frame; hops - how many devices the frame has passed so far. Owner thread only.
    // Postcondition: returns nothing - FrameSent (it is on the cable, arriving at the next tick) or FrameDropped (why).
    private void SendCore(NetworkInterface outPort, EthernetFrame frame, int hops)
    {
        // Step 22.2: a SUBINTERFACE has no cable of its own - the frame goes out of its PHYSICAL port, with the
        // subinterface's VLAN tag (so the switch at the other end of the trunk knows its VLAN). "is { } parent" = it has
        // a physical port - keep it in "parent"
        if (outPort.Parent is { } parent && outPort.SubinterfaceVlan is { } vlan)
        {
            if (!outPort.IsEnabled)
            {
                FrameDropped?.Invoke(this, new SimulationEventArgs(outPort.Device, outPort, frame, "the subinterface (or its port) is turned off"));
                return;
            }

            frame = frame.WithVlanTag(vlan);   // the same frame (same id), with the tag
            outPort = parent;                  // out of the physical port - the checks below are about it
        }

        // The checks, in order - the first one that fails is the reason. "switch" with no value = the first true "when"
        string? problem = true switch
        {
            _ when hops > MaxHops => "passed too many devices - the network has a loop",
            _ when !outPort.IsEnabled => "the port is turned off",
            _ when outPort.Connection is null => "no cable is plugged into the port",
            _ when outPort.Connection.State != ConnectionState.Up => "the cable's link is down",
            _ => null,   // no problem
        };

        // Room on the cables? (checked under the lock - the clock thread may be emptying the queue right now)
        if (problem is null)
        {
            lock (_queueLock)
            {
                if (_inTransit.Count >= MaxFramesInTransit)
                {
                    problem = "too many frames in the network at once";
                }
                else
                {
                    // On the cable: it arrives at the next tick. "!" = Connection is not null - checked just above
                    _inTransit.Add(new FrameInTransit(outPort, outPort.Connection!, frame, _currentTick + 1, hops));
                }
            }
        }

        // Tell whoever listens what happened ("?." = only when someone listens)
        if (problem is null)
            FrameSent?.Invoke(this, new SimulationEventArgs(outPort.Device, outPort, frame));
        else
            FrameDropped?.Invoke(this, new SimulationEventArgs(outPort.Device, outPort, frame, problem));
    }

    // Purpose:       Hands a frame that reached the end of its cable to the device there.
    // Precondition:  receives travel - the frame and where it came from; now - the simulation time of this tick (step 18).
    //                Owner thread only.
    // Postcondition: returns nothing - the device at the other end decided (ReceiveFrame); or, when the cable changed on
    //                the way (unplugged, link down, the far port turned off), the frame was dropped.
    private void Deliver(FrameInTransit travel, TimeSpan now)
    {
        // The port at the other end of the cable the frame was sent on
        NetworkInterface target = travel.Cable.GetOtherEndpoint(travel.FromPort);

        // The world may have changed while the frame was on the cable - check again before handing it over.
        // "ReferenceEquals" = is it still THE SAME cable object in the port (not unplugged, not a new cable)
        string? problem = true switch
        {
            _ when !ReferenceEquals(target.Connection, travel.Cable) => "the cable was unplugged on the way",
            _ when travel.Cable.State != ConnectionState.Up => "the cable's link went down on the way",
            _ when !target.IsEnabled => "the receiving port is turned off",
            _ => null,
        };

        // Lost on the way
        if (problem is not null)
        {
            FrameDropped?.Invoke(this, new SimulationEventArgs(target.Device, target, travel.Frame, problem));
            return;
        }

        // 🧩 POLYMORPHISM: the engine does not ask what kind of device this is - each kind decides for itself.
        // It gets a context that remembers how many devices the frame has passed (one more now), and the time
        target.Device.ReceiveFrame(target, travel.Frame, new DeliveryContext(this, travel.Frame, travel.Hops + 1, now));
    }

    // What a device receives as its IFrameContext: its decisions come back to the engine, with the frame's hop count.
    // "private sealed class ... (SimulationEngine engine, EthernetFrame delivered, int hops, TimeSpan now)" = a small class
    // with a "primary constructor" - the values in the brackets are kept for its methods. "delivered" (step 21) = the
    // frame that arrived - so Send can tell "passing THIS frame on" from "sending a NEW frame"
    private sealed class DeliveryContext(SimulationEngine engine, EthernetFrame delivered, int hops, TimeSpan now) : IFrameContext
    {
        // Step 18: the simulation time of the tick the frame arrived in (see IFrameContext)
        public TimeSpan Now => now;

        // Purpose:       The device sends a frame out of one of its ports (see IFrameContext).
        // Precondition:  receives outPort; frame.
        // Postcondition: returns nothing - the engine puts it on the next cable. Passing the SAME frame on (a switch - step
        //                22: also a copy with another VLAN tag, which keeps the frame's id) keeps
        //                its hop count - that is how a switch loop is caught; a NEW frame (an answer, or a router's new
        //                envelope - step 21) starts again from 0: a loop of routers is stopped by the packet's TTL instead.
        //                "frame.Id == delivered.Id" = is it the same frame (the same object, or a re-tagged copy of it)
        public void Send(NetworkInterface outPort, EthernetFrame frame) =>
            engine.SendCore(outPort, frame, frame.Id == delivered.Id ? hops : 0);

        // Purpose:       The device took the frame (see IFrameContext).
        // Precondition:  receives inPort; frame.
        // Postcondition: returns nothing - FrameAccepted was raised.
        public void Accept(NetworkInterface inPort, EthernetFrame frame) =>
            engine.FrameAccepted?.Invoke(engine, new SimulationEventArgs(inPort.Device, inPort, frame));

        // Purpose:       The device dropped the frame (see IFrameContext).
        // Precondition:  receives inPort; frame; reason.
        // Postcondition: returns nothing - FrameDropped was raised with the reason.
        public void Drop(NetworkInterface inPort, EthernetFrame frame, string reason) =>
            engine.FrameDropped?.Invoke(engine, new SimulationEventArgs(inPort.Device, inPort, frame, reason));
    }
}
