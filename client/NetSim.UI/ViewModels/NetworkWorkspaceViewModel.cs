using System;                                 // brings in EventArgs - the details an event hands over; DateTime; Func<T>
using System.Collections.ObjectModel;         // brings in ObservableCollection<T> - the list of open device windows (step 22.3)
using System.ComponentModel;                  // brings in PropertyChangedEventArgs - "a panel's IsOpen changed" (step 22.3)
using System.Linq;                            // brings in FirstOrDefault, MinBy, ToList - searching the open windows (step 22.3)
using System.Threading.Tasks;                 // brings in Task - the Save / Reload buttons wait for the server (step 15)
using CommunityToolkit.Mvvm.ComponentModel;   // brings in [ObservableProperty] - writes a property that tells the screen when it changes (step 13)
using CommunityToolkit.Mvvm.Input;            // brings in [RelayCommand] - turns a method into a Command a button can call
using NetSim.Application.Services;            // brings in IProjectService - saves / reloads the project and its network (step 15)
using NetSim.Application.State;               // brings in IApplicationState (which project is open) and IAutosaveStatus (step 15)
using NetSim.Core.Devices;                    // brings in NetworkDevice - the device the canvas asks to show (step 9)
using NetSim.UI.Common;                       // brings in ViewModelBase - the base class of every screen
using NetSim.UI.Dialogs;                      // brings in IDialogService - the "are you sure?" window (step 15)
using NetSim.UI.Navigation;                   // brings in INavigationService (moving between screens) and INavigationAware

namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// The Network Workspace screen: the place where the user builds the network of the open project.
// It holds the Device Library panel (left), the Network Canvas (the rest) and the floating device windows above the
// canvas (step 22.3 - until then one Device Properties panel stuck to the right edge, step 9), and knows whether a
// project is open. It is the one that CONNECTS them: when the canvas asks for a device's properties (a double-click),
// this screen opens a floating window on that device - or brings its window to the front when it is already open.
// Step 15: its toolbar saves the network to the server, reloads the last saved version, and shows the autosave's news.
// "partial" = CommunityToolkit.Mvvm writes a second half of this class at build time (for [RelayCommand]).
// ": ViewModelBase" = it inherits ErrorMessage, IsBusy and "property changed".
// "INavigationAware" = the navigation service tells this screen when it is shown (OnNavigatedTo) and when it is left (OnNavigatedFrom)
public partial class NetworkWorkspaceViewModel : ViewModelBase, INavigationAware
{
    // "private readonly" = only this class sees them; set once in the constructor, never replaced
    private readonly IApplicationState _applicationState;     // which project is open
    private readonly INavigationService _navigationService;   // moving between screens
    private readonly IProjectService _projectService;         // step 15: saves / reloads the project and its network
    private readonly IDialogService _dialogService;           // step 15: asks "are you sure?" before a reload
    private readonly IAutosaveStatus _autosaveStatus;         // step 15: news from the autosave thread
    private readonly ISimulationService _simulation;          // step 17: the simulation clock and its news

    // Step 22.3: builds a NEW Device Properties panel for every window that opens (each window has its own panel, its
    // own boxes and its own table timer). A "recipe" from the DI container - calling it gives a fresh panel
    private readonly Func<DevicePropertiesViewModel> _createProperties;

    // Step 22.3: at most this many windows are open together - every open window reads its tables twice a second, and
    // more than this only covers the canvas. Opening one more closes the one at the very back
    private const int MaxOpenWindows = 8;

    // Step 22.3: where the first window opens (units from the canvas area's top-left corner), and how far each next one
    // moves down and right - so a new window never hides the previous one exactly (a "cascade", like in Windows)
    private const double FirstWindowOffset = 24;
    private const double CascadeStep = 28;

    // Step 22.3: the highest ZIndex given so far - the next window brought to the front gets one more than this
    private int _topZIndex;

    // Step 22.3: how many windows were opened since the screen was built - picks the next place in the cascade
    private int _openedWindowCount;

    // A short line in the toolbar that says what the last Save / Reload / autosave did (e.g. "Saved at 14:05:12").
    // [ObservableProperty] = CommunityToolkit writes a public "SnapshotStatusText" property that tells the screen when it changes
    [ObservableProperty]
    private string? _snapshotStatusText;

    // Step 17: what the simulation did last, e.g. "PC2 received: Test message from PC1" (shown next to Play / Pause)
    [ObservableProperty]
    private string? _simulationStatusText;

    // Purpose:       Builds the screen, and starts listening to "the open project changed", to the canvas's
    //                "show the properties of this device", and to the autosave's news (step 15).
    // Precondition:  receives deviceLibrary - the Device Library panel; canvas - the Network Canvas;
    //                createProperties - builds a new Device Properties panel for each floating window (step 22.3;
    //                until then one panel, step 9); applicationState - which project is open;
    //                projectService - saves / reloads the project and its network (step 15);
    //                dialogService - the "are you sure?" window (step 15); autosaveStatus - the autosave's news (step 15);
    //                simulation - the simulation clock and its news (step 17);
    //                navigationService - moving between screens (all passed in by the DI container; none may be null).
    // Postcondition: returns nothing (a constructor) - the screen holds the library and the canvas, has no device window
    //                open, and listens to the events until it is left.
    public NetworkWorkspaceViewModel(
        DeviceLibraryViewModel deviceLibrary,
        NetworkCanvasViewModel canvas,
        Func<DevicePropertiesViewModel> createProperties,
        IApplicationState applicationState,
        IProjectService projectService,
        IDialogService dialogService,
        IAutosaveStatus autosaveStatus,
        ISimulationService simulation,
        INavigationService navigationService)
    {
        DeviceLibrary = deviceLibrary;            // keep the Device Library panel
        Canvas = canvas;                          // keep the Network Canvas (step 3)
        // Step 22.3: keep the recipe for new panels. If it is missing (null), stop right away with a clear error
        _createProperties = createProperties ?? throw new ArgumentNullException(nameof(createProperties));
        _applicationState = applicationState;     // keep the application state
        _navigationService = navigationService;   // keep the navigation service
        _projectService = projectService;         // step 15: keep the project service
        _dialogService = dialogService;           // step 15: keep the dialog service
        _autosaveStatus = autosaveStatus;         // step 15: keep the autosave's news
        _simulation = simulation;                 // step 17: keep the simulation

        // "+=" = when the event is raised, run the named method on the right.
        // A NAMED method (not a small inline function) so it can be removed again with "-=" in OnNavigatedFrom
        _applicationState.CurrentProjectChanged += OnCurrentProjectChanged;      // a project opened / closed
        Canvas.DevicePropertiesRequested += OnDevicePropertiesRequested;          // step 9: a double-click on a device
        _autosaveStatus.StatusChanged += OnAutosaveStatusChanged;                 // step 15: the autosave tried to save
        _simulation.ActivityReported += OnSimulationActivity;                     // step 17: a frame arrived or was dropped
        _simulation.RunningChanged += OnSimulationRunningChanged;                 // step 17: Play / Pause was pressed
        AttachSimulationMode();                                                   // step 26: the simulation mode (the other file)
    }

    // Is a project open? false = the screen shows "No project is currently open" instead of the workspace.
    // "=>" = computed every time it is read; "is not null" = there IS an open project
    public bool HasCurrentProject => _applicationState.CurrentProject is not null;

    // Step 17: is the simulation clock ticking? The Play / Pause button shows it (pressed = running)
    public bool IsSimulationRunning => _simulation.IsRunning;

    // Purpose:       Step 17 - the toolbar's Play / Pause button: pauses a running simulation, or lets a paused one go on.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the clock runs or is paused (RunningChanged then refreshes the button).
    // [RelayCommand] = CommunityToolkit makes "ToggleSimulationCommand", which the button calls
    [RelayCommand]
    private void ToggleSimulation()
    {
        // "if running -> pause, otherwise -> start"
        if (_simulation.IsRunning)
            _simulation.Pause();
        else
            _simulation.Start();
    }

    // The Device Library panel on the left side. The view shows it with DeviceLibraryView. Only "get" = never replaced
    public DeviceLibraryViewModel DeviceLibrary { get; }

    // The Network Canvas in the middle. The view shows it with NetworkCanvasControl (step 3)
    public NetworkCanvasViewModel Canvas { get; }

    // Step 22.3: the floating windows open now, one per device. The view draws each one above the canvas, at its own
    // place and size (DeviceWindowView). "= []" = it starts empty and is never replaced - windows are only added / removed
    public ObservableCollection<DeviceWindowViewModel> DeviceWindows { get; } = [];

    // Purpose:       The "Go to Projects" button (shown when no project is open) - moves to the Projects screen.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the Projects screen is shown. ([RelayCommand] makes "GoToProjectsCommand" for the button)
    [RelayCommand]
    private void GoToProjects() => _navigationService.NavigateTo<ProjectsViewModel>();   // <ProjectsViewModel> = which screen to show

    // Purpose:       The toolbar's Save button (step 15): saves the open project AND its network to the server now,
    //                without waiting for the autosave.
    // Precondition:  receives nothing. A project should be open.
    // Postcondition: returns a Task that ends when the server answered. The status line says "Saved at ..." or why it failed.
    // [RelayCommand] on an "async Task" method = CommunityToolkit writes "SaveNetworkCommand"; while it runs, the button
    // is disabled by itself, so a double click can't send two saves
    [RelayCommand]
    private async Task SaveNetworkAsync()
    {
        // The same save as the main Save of the app (ProjectService.SaveCurrentProjectAsync, step 15.4)
        var result = await _projectService.SaveCurrentProjectAsync();

        // "? :" = success -> the time; failure -> the reason
        SnapshotStatusText = result.IsSuccess
            ? $"Saved at {DateTime.Now:HH:mm:ss}"
            : result.ErrorMessage;
    }

    // Purpose:       The toolbar's Reload button (step 15): throws away the changes on the canvas and loads the last
    //                version saved on the server.
    // Precondition:  receives nothing. A project should be open.
    // Postcondition: returns a Task. When there are unsaved changes, the user is asked first; if she cancels, nothing
    //                changes. Otherwise the network and the canvas are exactly as last saved, and the status line says so
    //                (or why it failed).
    [RelayCommand]
    private async Task ReloadNetworkAsync()
    {
        // Unsaved changes would be lost - ask first. "isDestructive: true" = the confirm button is shown in red
        if (_applicationState.IsCurrentProjectDirty)
        {
            var confirmed = await _dialogService.ShowConfirmationAsync(
                "Reload the saved network?",                                         // the title
                "Your changes since the last save will be lost.",                    // the message
                confirmText: "Reload",                                               // the confirm button
                isDestructive: true);

            // She cancelled - stop, nothing changes
            if (!confirmed)
                return;
        }

        // Load the last saved network from the server (ProjectService.ReloadCurrentNetworkAsync, step 15.6)
        var result = await _projectService.ReloadCurrentNetworkAsync();

        // "? :" = success -> the time; failure -> the reason
        SnapshotStatusText = result.IsSuccess
            ? $"Reloaded the saved network at {DateTime.Now:HH:mm:ss}"
            : result.ErrorMessage;
    }

    // Purpose:       Called by the navigation service every time this screen is shown.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the screen read HasCurrentProject again, in case a project was opened or closed
    //                while we were on another screen.
    void INavigationAware.OnNavigatedTo() => OnPropertyChanged(nameof(HasCurrentProject));

    // Purpose:       Called by the navigation service when the user leaves this screen - stops listening.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - neither this screen nor its canvas nor any device window listens to the
    //                Application layer any more, and no device window is open.
    //                Why: those states live for the whole sign-in, but a NEW workspace screen is made every time it is
    //                opened - without this, old screens would keep listening (and stay in memory) forever.
    void INavigationAware.OnNavigatedFrom()
    {
        _applicationState.CurrentProjectChanged -= OnCurrentProjectChanged;    // "-=" = stop listening to "project changed"
        Canvas.DevicePropertiesRequested -= OnDevicePropertiesRequested;        // step 9: stop listening to the canvas's double-clicks
        _autosaveStatus.StatusChanged -= OnAutosaveStatusChanged;               // step 15: stop listening to the autosave
        _simulation.ActivityReported -= OnSimulationActivity;                   // step 17: and to the simulation
        _simulation.RunningChanged -= OnSimulationRunningChanged;
        DetachSimulationMode();                                                // step 26: and the simulation mode
        Canvas.Detach();                                                       // the canvas stops listening to its states

        // Step 22.3: close every device window, and each panel stops listening too.
        // ToList() = a copy of the list first - RemoveWindow takes windows out of DeviceWindows while we go over it
        foreach (var window in DeviceWindows.ToList())
        {
            RemoveWindow(window);
        }
    }

    // Purpose:       Runs when a project is opened or closed.
    // Precondition:  receives sender, e - the event's values (not used); called by CurrentProjectChanged.
    // Postcondition: returns nothing - the screen was told that HasCurrentProject may have changed (it shows / hides the
    //                workspace), and the status line of the previous project was cleared.
    private void OnCurrentProjectChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(HasCurrentProject));   // the screen checks again whether a project is open
        SnapshotStatusText = null;                      // the previous project's status line does not belong here
    }

    // Purpose:       Step 15 - shows the autosave's news in the status line.
    // Precondition:  receives sender - the autosave (not used); text - what happened. Always called on the UI thread
    //                (the autosave posts it there), so it may change the screen directly.
    // Postcondition: returns nothing - the status line shows the text.
    private void OnAutosaveStatusChanged(object? sender, string text) => SnapshotStatusText = text;

    // Purpose:       Step 17 - shows what the simulation did last in its status line.
    // Precondition:  receives sender (not used); text - e.g. "PC2 received: Test message from PC1". Always on the UI thread
    //                (the engine hands its work to the UI thread), so it may change the screen directly.
    // Postcondition: returns nothing - the simulation status line shows the text.
    private void OnSimulationActivity(object? sender, string text) => SimulationStatusText = text;

    // Purpose:       Step 17 - Play / Pause was pressed: refresh the button.
    // Precondition:  receives sender, e - the event's values (not used).
    // Postcondition: returns nothing - the screen read IsSimulationRunning (and, step 26, IsSimulationMode) again.
    private void OnSimulationRunningChanged(object? sender, EventArgs e) => RefreshSimulationButtons();

    // Purpose:       Step 9 - runs when the canvas asks for a device's properties (the user double-clicked it).
    //                Step 22.3: opens a floating window for it, or brings its window to the front.
    // Precondition:  receives sender - who raised it (the canvas view model, not used); device - the double-clicked device.
    // Postcondition: returns nothing - exactly one window shows that device, and it is in front of all the others.
    //                When MaxOpenWindows were already open, the one at the very back was closed to make room.
    private void OnDevicePropertiesRequested(object? sender, NetworkDevice device)
    {
        // Is a window already open on this device? "FirstOrDefault" = the first window that passes the test, or null.
        // ReferenceEquals = the very same device object (two devices are never "equal" just because they look alike)
        var existing = DeviceWindows.FirstOrDefault(w => ReferenceEquals(w.Device, device));

        // Yes - don't open a second one, just put it in front
        if (existing is not null)
        {
            BringWindowToFront(existing);
            return;   // stop here
        }

        // Full - close the window at the very back (the lowest ZIndex = the one used least recently).
        // MinBy = the item with the smallest value; "!" = we know it is not null, the list has MaxOpenWindows items
        if (DeviceWindows.Count >= MaxOpenWindows)
        {
            RemoveWindow(DeviceWindows.MinBy(w => w.ZIndex)!);
        }

        // A new panel of its own, opened on the device (its name, ports, tables...)
        var properties = _createProperties();
        properties.Open(device);

        // Where it opens: the next place in the cascade. "%" = the remainder - after 8 places it starts from the corner again
        var offset = FirstWindowOffset + (_openedWindowCount % MaxOpenWindows) * CascadeStep;
        _openedWindowCount++;   // the next window takes the next place

        // The frame around the panel: place, size, and the highest ZIndex (in front). "++_topZIndex" = add one, then use it.
        // BringWindowToFront = what the window does when it is clicked (a method group - the method itself is handed over)
        var window = new DeviceWindowViewModel(device, properties, offset, offset, ++_topZIndex, BringWindowToFront);

        // The panel closes itself (its X button, the device was deleted, another project was opened) by setting
        // IsOpen = false - listen for that, so the window is taken away at the same moment
        properties.PropertyChanged += OnPropertiesPropertyChanged;

        DeviceWindows.Add(window);   // the view draws it now
    }

    // Purpose:       Step 22.3 - puts one window in front of all the others.
    // Precondition:  receives window - one of the open windows (not null).
    // Postcondition: returns nothing - the window has the highest ZIndex (nothing changes if it already has it).
    private void BringWindowToFront(DeviceWindowViewModel window)
    {
        // Already the top one - nothing to do (and the number does not grow on every click)
        if (window.ZIndex == _topZIndex)
        {
            return;   // stop here
        }

        window.ZIndex = ++_topZIndex;   // one more than any window has - it is drawn last, on top
    }

    // Purpose:       Step 22.3 - runs when a property of one of the windows' panels changed; takes the window away when
    //                its panel was closed.
    // Precondition:  receives sender - the panel (a DevicePropertiesViewModel); e - which property changed.
    // Postcondition: returns nothing - when the panel's IsOpen became false, its window is no longer in DeviceWindows and
    //                the panel no longer listens to anything. Any other change: nothing happens.
    private void OnPropertiesPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Only "IsOpen changed to false" matters here. "is not X p" = not a panel -> stop; "nameof" = the name as text,
        // checked by the compiler (a typo fails the build)
        if (e.PropertyName != nameof(DevicePropertiesViewModel.IsOpen) || sender is not DevicePropertiesViewModel properties
            || properties.IsOpen)
        {
            return;   // stop here
        }

        // Find the window of this panel - and take it away (it may already be gone: then there is nothing to do)
        var window = DeviceWindows.FirstOrDefault(w => ReferenceEquals(w.Properties, properties));
        if (window is not null)
        {
            RemoveWindow(window);
        }
    }

    // Purpose:       Step 22.3 - takes one window away for good.
    // Precondition:  receives window - one of the open windows (not null).
    // Postcondition: returns nothing - the window is no longer drawn, the workspace no longer listens to its panel, and
    //                the panel stopped listening to the application and stopped its table timer (so it can be freed).
    private void RemoveWindow(DeviceWindowViewModel window)
    {
        window.Properties.PropertyChanged -= OnPropertiesPropertyChanged;   // first stop listening - so closing it below does not call us again
        DeviceWindows.Remove(window);                                       // the view stops drawing it
        window.Properties.Detach();                                         // the panel stops listening and stops its timer
    }
}
