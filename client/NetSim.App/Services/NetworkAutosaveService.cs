using System;                           // EventHandler, TimeSpan, IDisposable, DateTime
using System.Threading;                 // Thread, CancellationTokenSource - the background thread and how to stop it
using Avalonia.Threading;               // Dispatcher - runs a piece of code on the window's (UI) thread
using NetSim.Application.Persistence;   // INetworkRepository, NetworkStorageResult - where networks are stored
using NetSim.Application.Services;      // INetworkSnapshotService - the open network -> JSON text (step 13)
using NetSim.Application.State;         // IApplicationState - the open project and its "unsaved changes" flag
using NetSim.Core.Common;               // EntityId

// The "folder" this class belongs to. Other files reach it with "using NetSim.App.Services"
namespace NetSim.App.Services;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 15: saves the open network to the server by itself, every few seconds, on its OWN background thread.
// The work is split between two threads:
//   - the UI thread (the window's thread) does the fast part: it checks for unsaved changes and turns the network
//     into JSON text. Only the UI thread may touch the network - the user changes it on that thread, and reading it
//     from another thread in the middle of a change could see half a change (a cable plugged in at one end only).
//   - this background thread does the slow part: it waits between saves, sends the text to the server, and waits
//     for the answer. The window never freezes, even when the server is slow or down.
// One service per sign-in (Scoped): MainWindowViewModel starts it when the workspace opens, and the sign-in "box"
// (scope) disposes it on sign-out, which stops the thread.
// "sealed" = no other class can be built on this one; "IDisposable" = it has something to clean up (the thread)
public sealed class NetworkAutosaveService : IDisposable, IAutosaveStatus
{
    // How often the thread checks for unsaved changes. A save only happens when something really changed
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);

    private readonly IApplicationState _applicationState;   // the open project, and "has unsaved changes"
    private readonly INetworkSnapshotService _snapshots;    // the open network -> JSON text
    private readonly INetworkRepository _repository;        // the server

    // "Stop" signal for the thread. Cancel() wakes the thread from its wait at once, and it ends
    private readonly CancellationTokenSource _stop = new();

    // The background thread itself, or null before Start
    private Thread? _thread;

    // Purpose:       Builds the service (the thread is NOT started yet - see Start).
    // Precondition:  receives applicationState, snapshots, repository - given by the DI container of this sign-in.
    // Postcondition: returns nothing (a constructor).
    public NetworkAutosaveService(IApplicationState applicationState, INetworkSnapshotService snapshots, INetworkRepository repository)
    {
        _applicationState = applicationState;   // keep the open-project state
        _snapshots = snapshots;                 // keep the network <-> JSON service
        _repository = repository;               // keep the server store
    }

    // Raised after every autosave try, ALWAYS on the UI thread (so a screen may show it directly).
    // The text says what happened, e.g. "Autosaved at 14:05:12 (85 ms)" or "Offline - autosave will try again"
    public event EventHandler<string>? StatusChanged;

    // Purpose:       Starts the background thread (only the first call does anything).
    // Precondition:  receives nothing. Called on the UI thread, when the workspace opens after sign-in.
    // Postcondition: returns nothing - the thread runs, and checks for unsaved changes every 20 seconds.
    public void Start()
    {
        // Already running - nothing to do
        if (_thread is not null)
            return;

        // A dedicated thread for the autosave.
        // IsBackground = true: it never keeps the program alive - when the window is closed, the program can end
        // even if this thread is in the middle of a wait. Name = what it is called in the debugger's thread list
        _thread = new Thread(Run) { IsBackground = true, Name = "NetSim autosave" };

        // Start it - from here on Run() runs on the new thread, in parallel with the window
        _thread.Start();
    }

    // Purpose:       The body of the background thread: wait, save if needed, again - until stopped.
    // Precondition:  receives nothing. Runs ONLY on the autosave thread (started by Start).
    // Postcondition: returns nothing - it ends when Dispose() cancels _stop.
    private void Run()
    {
        // "WaitOne(Interval)" = sleep up to 20 seconds, but wake at once if _stop is cancelled.
        // It returns true when it woke because of the stop signal -> leave the loop and end the thread
        while (!_stop.Token.WaitHandle.WaitOne(Interval))
        {
            // "try" = an error in one save must never kill the thread - the next round simply tries again
            try
            {
                SaveOnce();
            }
            catch (Exception)
            {
                // Nothing to do here: SaveOnce reports its own problems, and the next round tries again
            }
        }
    }

    // Purpose:       One autosave round (runs on the autosave thread).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing. If the open project had unsaved changes, its network was sent to the server,
    //                and StatusChanged was raised on the UI thread; if not, nothing happened.
    private void SaveOnce()
    {
        // Stopped in the meantime (sign-out) - do nothing
        if (_stop.IsCancellationRequested)
            return;

        // 1) The FAST part, on the UI thread: "Invoke" runs CaptureOnUiThread on the window's thread, and this
        //    thread waits for its answer. null = nothing to save
        var capture = Dispatcher.UIThread.Invoke(CaptureOnUiThread);
        if (capture is null)
            return;

        // 2) The SLOW part, here on the autosave thread: send it to the server and wait for the answer
        //    (with the time limits and the retries of step 15.1). The window keeps working meanwhile.
        //    ".GetAwaiter().GetResult()" = wait here for the async method to finish - fine on this thread,
        //    which has nothing else to do; never do this on the UI thread, it would freeze the window
        var result = _repository.SaveAsync(capture.Value.ProjectId, capture.Value.Json).GetAwaiter().GetResult();

        // 3) Back on the UI thread to report. "Post" = queue it for the UI thread and don't wait
        Dispatcher.UIThread.Post(() => ReportOnUiThread(capture.Value.ProjectId, result));
    }

    // Purpose:       Takes what the autosave needs, on the UI thread (step 15).
    // Precondition:  receives nothing. Runs ONLY on the UI thread (through Dispatcher.Invoke).
    // Postcondition: returns null when there is nothing to save (no open project, or no unsaved changes);
    //                otherwise returns the project's id and its network as JSON text, and marks the project "saved".
    // Why it marks "saved" already now: if the user changes something WHILE the text travels to the server, that change
    // marks the project "unsaved" again - and the next round saves it. If the save fails, ReportOnUiThread marks it
    // "unsaved" again. Marking it only after the answer would wrongly hide a change made during the trip
    private (EntityId ProjectId, string Json)? CaptureOnUiThread()
    {
        // No open project, or nothing changed since the last save. "is not { } project" = it is null
        if (_applicationState.CurrentProject is not { } project || !_applicationState.IsCurrentProjectDirty)
            return null;

        // The network as JSON text (step 13). On failure (no network open) there is nothing to save
        var snapshot = _snapshots.SaveCurrentNetworkToJson();
        if (!snapshot.IsSuccess)
            return null;

        // "Saved" for now (see Purpose above)
        _applicationState.MarkCurrentProjectClean();

        // The two things the slow part needs. "!" = Value is always filled on success
        return (project.Id, snapshot.Value!);
    }

    // Purpose:       Reports how an autosave went, on the UI thread (step 15).
    // Precondition:  receives projectId - the project that was saved; result - the server's answer.
    //                Runs ONLY on the UI thread (through Dispatcher.Post).
    // Postcondition: returns nothing. On failure the project is marked "unsaved" again (if it is still the open one),
    //                so the next round tries again; StatusChanged was raised with a short text.
    private void ReportOnUiThread(EntityId projectId, NetworkStorageResult result)
    {
        // Signed out in the meantime - nobody to report to
        if (_stop.IsCancellationRequested)
            return;

        // It failed, and the same project is still open -> its changes are NOT on the server: mark it "unsaved" again.
        // "?." = CurrentProject may be null (the project was closed meanwhile); then there is nothing to mark
        if (!result.Success && _applicationState.CurrentProject?.Id == projectId)
            _applicationState.MarkCurrentProjectDirty();

        // A short text for the status line. Two "? :" in a row: success / no connection / the server said no.
        // "HH:mm:ss" = the local time; "TotalMilliseconds:0" = the response time in whole milliseconds
        string text = result.Success
            ? $"Autosaved at {DateTime.Now:HH:mm:ss} ({result.RoundTrip.TotalMilliseconds:0} ms)"
            : result.IsConnectionProblem
                ? "Offline - autosave will try again"
                : $"Autosave failed: {result.Message}";

        // Tell whoever listens (the workspace's status line, step 15.6)
        StatusChanged?.Invoke(this, text);
    }

    // Purpose:       Stops the background thread (called by the DI scope on sign-out).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the stop signal is set; the thread wakes and ends by itself.
    // No Join (no waiting for the thread here): the thread may be waiting for the UI thread at this very moment,
    // and waiting for it from the UI thread would make each wait for the other forever (a "deadlock").
    // And no _stop.Dispose(): the thread may still read _stop once more on its way out, and reading a disposed signal
    // throws - on a thread of its own, that error would close the whole program
    public void Dispose()
    {
        _stop.Cancel();   // wake the thread and tell it to end
    }
}
