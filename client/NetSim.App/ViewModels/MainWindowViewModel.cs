using System;                                      // IServiceProvider
using CommunityToolkit.Mvvm.Input;               // RelayCommand / IRelayCommand - a ready-made "invoke this method" command, bindable from XAML
using Microsoft.Extensions.DependencyInjection;    // GetRequiredService<T>() - ask the DI container to build/hand us an instance of T
using NetSim.Application.State;                    // ICurrentUser - who is signed in, for the workspace services
using NetSim.UI.ViewModels;                        // ShellViewModel - the signed-in simulator workspace, ported from NetSim.UI
using NetSim.App.Services;                         // NetworkAutosaveService (step 15), AuthApiClient.SessionEnded (step 16.6)
using Avalonia.Threading;                          // Dispatcher - runs code on the UI thread (step 16.6)


namespace NetSim.App.ViewModels;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

/// <summary>
/// The view model for the whole window. Its only job is <b>navigation</b>:
/// it holds whichever screen is currently visible (login / register / the signed-in
/// screen) in <see cref="CurrentPage"/>, and swaps it when asked.
/// </summary>
public sealed class MainWindowViewModel : ViewModelBase
{
    // Saved for later use in ShowSignedIn: building a ShellViewModel means building a whole tree of
    // other services underneath it (canvas engine, device services, etc.), and the DI container
    // already knows how to do that - we don't want to wire that tree up by hand here
    private readonly IServiceProvider _services;


    // The screen shown right now. "= null!" = it starts as null, but we promise the compiler it is
    // filled before anyone reads it (the constructor calls ShowLogin)
    private object _currentPage = null!;

    // Who is signed in. "string?" = can be null; null = nobody is signed in
    private string? _signedInEmail;

    // The role of the signed-in user: "User" or "Admin"
    private string? _signedInRole;

    // The JWT the server gave at login; sent with the admin requests
    private string? _signedInToken;
    
    // The "box" that holds this sign-in's Shell and navigation service (both registered as Scoped).
    // Opened on sign-in, disposed on sign-out. null = nobody is signed in
    private IServiceScope? _workspaceScope;



    // Purpose: Builds the main window's view model, creates the top-bar commands and shows the sign-in screen.
        // Input:   services - the DI container built in App.axaml.cs.
    // Output:  none (a constructor) - a new MainWindowViewModel.
    // The constructor. services = the DI container built in App.axaml.cs
    public MainWindowViewModel(IServiceProvider services)
    {
        // Keep the container for ShowWorkspace
        _services = services;


        // Wraps ShowLogin so it can be bound to a button's Command in XAML (the "Sign out" button) -
        // in MVVM the View never calls C# methods directly, it only binds to Commands/Properties
        SignOutCommand = new RelayCommand(ShowLogin);

        // The same for the "Manage users" button
        ManageUsersCommand = new RelayCommand(ShowUsers);

        // Step 16.6: when any answer from the server says the session has ended, go back to the sign-in screen.
        // The window lives as long as the program, so it never needs to stop listening
        AuthApiClient.SessionEnded += OnSessionEnded;

        // Runs once so the app actually has something to show on first launch; without this,
        // CurrentPage would still be null when the window first renders
        ShowLogin();
    }

    // Purpose:       Step 16.6 - the server refused a request because this session has ended: sends the user back to
    //                the sign-in screen with a clear reason.
    // Precondition:  receives nothing. May be called on ANY thread (e.g. the autosave's), and several times in a row
    //                (a few requests may be refused one after the other).
    // Postcondition: returns nothing. On the UI thread, if someone is still signed in: the sign-in screen is shown with
    //                the reason, and the sign-in "box" is closed (which also stops the autosave thread). Otherwise nothing.
    private void OnSessionEnded() => Dispatcher.UIThread.Post(() =>
    {
        // Nobody is signed in any more (an earlier refusal already brought us here) - do it only once
        if (SignedInEmail is null)
            return;

        // Back to the sign-in screen: forgets the user and closes the sign-in "box" (the autosave stops with it)
        ShowLogin();

        // Tell the user WHY. "is LoginViewModel login" = the page is the sign-in screen; keep it in "login"
        if (CurrentPage is LoginViewModel login)
        {
            login.ShowNotice("You were signed out: your account was signed in on another computer, your password was changed, or 8 hours passed. Please sign in again.");
        }
    });

    // The commands the buttons of the top bar are bound to. "{ get; }" = set once in the constructor
    public IRelayCommand SignOutCommand { get; }       // the "Sign out" button
    public IRelayCommand ManageUsersCommand { get; }   // the "Manage users" button (admins only)

    /// <summary>The screen shown right now. The window binds its content to this.</summary>
    public object CurrentPage
    {
        get => _currentPage;
        // Private on purpose - which screen is showing is this ViewModel's own decision, nothing
        // outside this class should be able to force a screen change directly
        private set   // only this class can change it
        {
            // Inside "set", the word "value" is the new value that was assigned.
            // SetProperty (from the base ViewModelBase) stores the value and raises
            // PropertyChanged("CurrentPage") - this is literally how Avalonia's binding system
            // knows to refresh the window and display the new page.
            // "ref" hands SetProperty the field itself, not a copy of its value, so it can change it
             SetProperty(ref _currentPage, value);

            // IsWorkspaceActive/IsAuthActive are computed from CurrentPage below, but C# has no way
            // of knowing that automatically - changing CurrentPage doesn't by itself notify anything
            // bound to these two, so we raise their change notifications by hand here
            OnPropertyChanged(nameof(IsWorkspaceActive));   // tell the screen that IsWorkspaceActive may have changed
            OnPropertyChanged(nameof(IsAuthActive));   // tell the screen that IsAuthActive may have changed
        }
    }

    /// <summary>True once signed in - the window shows the full-window signed-in layout
    /// instead of the narrow branding+card auth layout.</summary>
    // Computed rather than a stored bool flag, so it can never drift out of sync with reality -
    // CurrentPage is the single source of truth, this just asks what's currently sitting in it.
    // "is X or Y" = the current page is an object of class X or of class Y
    public bool IsWorkspaceActive => CurrentPage is ShellViewModel or UsersViewModel;


    // The exact opposite of IsWorkspaceActive - kept as its own property because the XAML needs to
    // bind to both directions (auth layout vs. workspace layout), which reads cleaner than negating
    // IsWorkspaceActive inside markup
    public bool IsAuthActive => !IsWorkspaceActive;

    // The email of the signed-in user, shown in the top bar. null = nobody is signed in
    public string? SignedInEmail
    {
        get => _signedInEmail;
        private set => SetProperty(ref _signedInEmail, value);   // store the new value and tell the screen it changed
    }

    // The role of the signed-in user
    public string? SignedInRole
    {
        get => _signedInRole;
        private set   // only this class can change it
        {
            // Store the new role and tell the screen
            SetProperty(ref _signedInRole, value);

            // IsAdmin is computed from the role, so the screen is told by hand that it changed too
            OnPropertyChanged(nameof(IsAdmin));   // tell the screen that IsAdmin may have changed
        }
    }

    /// <summary>True when the signed-in user may access the "Manage users" screen.</summary>
    public bool IsAdmin => SignedInRole == "Admin";


    // Purpose: Clears the signed-in user and shows a fresh sign-in screen.
    // Input:   nothing.
    // Output:  nothing (CurrentPage becomes a new LoginViewModel).
    // Shows the sign-in screen
    private void ShowLogin()
    {
        // Also reached from sign-out (via SignOutCommand), so this has to actively reset state back
        // to "nobody signed in" - it's not just a startup-only path
        SignedInEmail = null;
        SignedInRole = null;   // no role
        
        // Throw away the previous user's Shell and navigation history, so the next sign-in starts clean.
        // "?." = only if there is a scope (there isn't one on first launch)
        _workspaceScope?.Dispose();
        _workspaceScope = null;   // no box is open now

        _signedInToken = null;   // forget the previous user's token


        // A fresh instance every time (not resolved from DI - LoginViewModel has no dependencies of
        // its own here) so that any half-filled form state doesn't linger if the user comes back to
        // this screen later
        var login = new LoginViewModel();

        // LoginViewModel doesn't know anything about navigation or about this class - it just raises
        // an event when the user wants to switch screens, and whoever owns navigation (us) decides
        // what that actually means. This is what keeps the screen and the navigation logic decoupled.
        // "+=" = when this event is raised, call this method
        login.SwitchToRegisterRequested += ShowRegister;              // "Create an account" was pressed
        login.SignedIn += ShowSignedIn;                               // the login succeeded
        login.SwitchToForgotPasswordRequested += ShowForgotPassword;  // "Forgot password?" was pressed
        login.VerificationRequired += ShowVerifyEmail;                // the email still has to be verified


        // Put the screen in the window
        CurrentPage = login;
    }

    // Purpose: Shows a fresh create-account screen and listens to its events.
    // Input:   nothing.
    // Output:  nothing (CurrentPage becomes a new RegisterViewModel).
    // Shows the "create account" screen
    private void ShowRegister()
    {
        // Same pattern as ShowLogin: a fresh instance, and listen for "user wants to go back to login"
        var register = new RegisterViewModel();
        register.SwitchToLoginRequested += ShowLogin;   // "Back to sign in" -> show the login screen

        // After the account is created, continue to the "enter your code" screen
        register.VerificationRequired += ShowVerifyEmail;

        // Put the screen in the window
        CurrentPage = register;
    }


    // Purpose: Shows the email-verification screen for one email address.
    // Input:   email - the address that has to be verified.
    // Output:  nothing (CurrentPage becomes a new VerifyEmailViewModel).
    // Shows the "enter the code we emailed you" screen. email = the address that has to be verified
    private void ShowVerifyEmail(string email)
    {
        // The register screen hands us the email through its VerificationRequired event, and we pass
        // it on to the new screen's constructor - so the user doesn't have to type it a second time
        var verify = new VerifyEmailViewModel(email);

        // After a successful verification (or "Back"), return to the sign-in screen
        verify.SwitchToLoginRequested += ShowLogin;

        // Put the screen in the window
        CurrentPage = verify;
    }


    // Purpose: Shows a fresh forgot-password screen.
    // Input:   nothing.
    // Output:  nothing (CurrentPage becomes a new ForgotPasswordViewModel).
    // Shows the "forgot my password" screen
     private void ShowForgotPassword()
    {
        // A fresh instance, and listen for "go back to the sign-in screen"
        var forgot = new ForgotPasswordViewModel();
        forgot.SwitchToLoginRequested += ShowLogin;   // "Back to sign in" -> show the login screen

        // Put the screen in the window
        CurrentPage = forgot;
    }


    // Purpose: Remembers who signed in and opens the signed-in screen.
    // Input:   email, role, token - the three values the server returned at login.
    // Output:  nothing.
    // Called by the SignedIn event of the login screen, with the three values the server returned
    private void ShowSignedIn(string email, string role, string token)
    {
        // Remember who signed in
        SignedInEmail = email;
        SignedInRole = role;   // remember the role ("User" / "Admin")
        _signedInToken = token;   // remember the token for later requests

        // And open the simulator

        ShowWorkspace();   // open the Shell
    }


    // Purpose: Shows the simulator workspace, built by the DI container.
    // Input:   nothing.
    // Output:  nothing (CurrentPage becomes the ShellViewModel).
    // Shows the simulator workspace
    private void ShowWorkspace()
    {
        // GetRequiredService walks the dependency graph registered at startup in CompositionRoot and
        // constructs everything ShellViewModel needs underneath it automatically - building that by
        // hand ("new ShellViewModel(...)") would mean knowing and wiring up its entire service tree
        // ourselves, which is exactly the problem a DI container exists to solve. "Required" means it
        // throws immediately if something's missing from the container, instead of returning null.
        //
        // Hand off to the simulator workspace ported from NetworkSimulator (stage 1: UI only,
        // in-memory - no server/database wiring yet)
        // Open a new box for this sign-in - but only if there isn't one yet: coming back from the
        // "Manage users" screen also calls ShowWorkspace, and must return to the same Shell.
        if (_workspaceScope is null)
        {
            _workspaceScope = _services.CreateScope();

            // Tell the new box who signed in, before anything inside it is built - the class service
            // reads this to know which classes are "mine". "!" = we promise it's not null here
            // (ShowSignedIn set it just before calling this method)
            _workspaceScope.ServiceProvider.GetRequiredService<ICurrentUser>().SignIn(SignedInEmail!, _signedInToken!);

            // Step 15: start the autosave thread of this sign-in. It belongs to the box, so sign-out (which disposes
            // the box) stops it
            _workspaceScope.ServiceProvider.GetRequiredService<NetworkAutosaveService>().Start();

        }

        // Build the Shell from inside the box, not from the main container, so it belongs to this sign-in
        CurrentPage = _workspaceScope.ServiceProvider.GetRequiredService<ShellViewModel>();

    }


    // Purpose: Shows the admin's user-management screen.
    // Input:   nothing (it uses the saved token).
    // Output:  nothing (CurrentPage becomes a new UsersViewModel; does nothing if nobody is signed in).
    // Shows the admin's "Manage users" screen
    private void ShowUsers()
    {
        // Without a token the server would refuse anyway, so there is nothing to show
        if ( _signedInToken is null)
            return;   // stop here - nothing more to do

        // The screen gets the token so it can prove to the server that an admin is asking
         var users = new UsersViewModel( _signedInToken);

        // When the user clicks "Back" on the users screen, go back to the simulator workspace
        users.BackRequested += ShowWorkspace;

        // Put the screen in the window
        CurrentPage = users;
    }

}
