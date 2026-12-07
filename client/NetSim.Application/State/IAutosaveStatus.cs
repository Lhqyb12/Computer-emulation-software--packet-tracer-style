using System;   // EventHandler

namespace NetSim.Application.State;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 15: news from the autosave, for the screens.
// Why an interface here: the autosave itself (NetworkAutosaveService) lives in NetSim.App, because it uses Avalonia's
// Dispatcher to move between threads. The screens live in NetSim.UI, which can't see NetSim.App (NetSim.App is built
// ON NetSim.UI, not the other way round). Both can see the Application layer - so the screens listen to this interface,
// and NetSim.App's autosave is the class behind it
public interface IAutosaveStatus
{
    // Raised after every autosave try, ALWAYS on the UI thread, with a short text for a status line,
    // e.g. "Autosaved at 14:05:12 (85 ms)" or "Offline - autosave will try again"
    event EventHandler<string>? StatusChanged;
}
