using System;                                 // brings in EventArgs - the details an event hands over; DateTime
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
// It holds the Device Library panel (left), the Network Canvas (middle) and the Device Properties panel (right, step 9),
// and knows whether a project is open. It is the one that CONNECTS them: when the canvas asks for a device's properties
// (a double-click), this screen opens the properties panel on that device.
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
    //                deviceProperties - the Device Properties panel (step 9); applicationState - which project is open;
    //                projectService - saves / reloads the project and its network (step 15);
    //                dialogService - the "are you sure?" window (step 15); autosaveStatus - the autosave's news (step 15);
    //                simulation - the simulation clock and its news (step 17);
    //                navigationService - moving between screens (all passed in by the DI container; none may be null).
    // Postcondition: returns nothing (a constructor) - the screen holds the three panels and listens to the three events
    //                until it is left.
    public NetworkWorkspaceViewModel(
        DeviceLibraryViewModel deviceLibrary,
        NetworkCanvasViewModel canvas,
        DevicePropertiesViewModel deviceProperties,
        IApplicationState applicationState,
        IProjectService projectService,
        IDialogService dialogService,
        IAutosaveStatus autosaveStatus,
        ISimulationService simulation,
        INavigationService navigationService)
    {
        DeviceLibrary = deviceLibrary;            // keep the Device Library panel
        Canvas = canvas;                          // keep the Network Canvas (step 3)
        DeviceProperties = deviceProperties;      // keep the Device Properties panel (step 9)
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

    // The Device Properties panel on the right side (step 9). The view shows it with DevicePropertiesView, only while it is open
    public DevicePropertiesViewModel DeviceProperties { get; }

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
    // Postcondition: returns nothing - neither this screen nor its canvas nor its properties panel listens to the
    //                Application layer any more.
    //                Why: those states live for the whole sign-in, but a NEW workspace screen is made every time it is
    //                opened - without this, old screens would keep listening (and stay in memory) forever.
    void INavigationAware.OnNavigatedFrom()
    {
        _applicationState.CurrentProjectChanged -= OnCurrentProjectChanged;    // "-=" = stop listening to "project changed"
        Canvas.DevicePropertiesRequested -= OnDevicePropertiesRequested;        // step 9: stop listening to the canvas's double-clicks
        _autosaveStatus.StatusChanged -= OnAutosaveStatusChanged;               // step 15: stop listening to the autosave
        _simulation.ActivityReported -= OnSimulationActivity;                   // step 17: and to the simulation
        _simulation.RunningChanged -= OnSimulationRunningChanged;
        Canvas.Detach();                                                       // the canvas stops listening to its states
        DeviceProperties.Detach();                                             // step 9: and so does the properties panel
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
    // Postcondition: returns nothing - the screen read IsSimulationRunning again.
    private void OnSimulationRunningChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(IsSimulationRunning));

    // Purpose:       Step 9 - runs when the canvas asks for a device's properties (the user double-clicked it).
    // Precondition:  receives sender - who raised it (the canvas view model, not used); device - the double-clicked device.
    // Postcondition: returns nothing - the Device Properties panel is open on that device.
    private void OnDevicePropertiesRequested(object? sender, NetworkDevice device) => DeviceProperties.Open(device);
}
