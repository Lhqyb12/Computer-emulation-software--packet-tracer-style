using System;                      // brings in EventArgs - the details an event hands over
using Avalonia;                    // brings in Point - a place on the screen (X, Y)
using Avalonia.Controls;           // brings in UserControl, Canvas, SizeChangedEventArgs
using Avalonia.Input;              // brings in PointerPressedEventArgs and the other mouse events
using Avalonia.Interactivity;      // brings in RoutingStrategies, RoutedEventArgs - how an event travels through the controls
using Avalonia.VisualTree;         // brings in FindAncestorOfType - "climb up the controls until you find one of this kind"
using NetSim.UI.ViewModels;        // brings in DeviceWindowViewModel - the place and size of this window

namespace NetSim.UI.Views;   // the "address" of this file: the Views part of the UI layer

// The code half of DeviceWindowView.axaml (step 22.3): moving the window by its title bar and resizing it by its corner.
// This is the only part of the floating window that is written in C# in the view, because it needs the mouse itself
// (where it was pressed, where it is now). It does not decide anything: it only measures how far the mouse moved and
// hands the new place / size to DeviceWindowViewModel, which keeps them inside the canvas area (MoveTo / ResizeTo).
// The same pattern as the canvas (step 4): press = remember where it started; move = start + how far the mouse went;
// release = stop. "Capture" = while the button is held, every mouse move comes to us, even when the mouse is faster
// than the window and leaves it for a moment.
// "partial" = the other half of this class is built from the .axaml file; ": UserControl" = a piece of screen
public partial class DeviceWindowView : UserControl
{
    // What the mouse is doing to the window right now
    private enum DragMode
    {
        None,     // nothing - the button is not held on the title bar or the corner
        Move,     // the title bar is held - the window follows the mouse
        Resize,   // the corner is held - the window's size follows the mouse
    }

    // What the mouse is doing now (starts as nothing)
    private DragMode _dragMode = DragMode.None;

    // Where the mouse was pressed, measured in the canvas area (so it does not change when the window itself moves)
    private Point _dragStart;

    // The window's place and size at the moment the mouse was pressed - every move is measured from them
    private double _startLeft;
    private double _startTop;
    private double _startWidth;
    private double _startHeight;

    // The canvas area the window floats in (the Canvas of the workspace's list of windows), or null before the window
    // is on the screen. Its size is the limit for moving and resizing
    private Canvas? _area;

    // Purpose:       Builds the window's controls and starts listening to the mouse.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing (a constructor) - every control of DeviceWindowView.axaml exists; pressing the title
    //                bar moves the window, pressing the corner resizes it, and any press brings it to the front.
    public DeviceWindowView()
    {
        // Load DeviceWindowView.axaml and build every control written in it (TitleBar and ResizeGrip among them)
        InitializeComponent();

        // Start a move / a resize when the title bar / the corner is pressed
        TitleBar.PointerPressed += OnTitleBarPointerPressed;
        ResizeGrip.PointerPressed += OnResizeGripPointerPressed;

        // While the button is held the mouse is "captured" by the title bar or the corner; their move / release events
        // travel up ("bubble") to this window, so listening here hears both
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += OnPointerCaptureLost;   // e.g. the app lost focus in the middle of a drag

        // Any press ANYWHERE in the window (also on a box or a button) brings it to the front.
        // RoutingStrategies.Tunnel = hear the press on its way DOWN to the control under the mouse, before that control
        // uses it up - a button or a text box would otherwise "swallow" it and we would never hear it
        AddHandler(PointerPressedEvent, OnAnyPointerPressed, RoutingStrategies.Tunnel);
    }

    // The window's view model (its place and size), or null for a moment while it is being built
    private DeviceWindowViewModel? ViewModel => DataContext as DeviceWindowViewModel;

    // Purpose:       Runs when the window is put on the screen - finds the canvas area and fits the window into it.
    // Precondition:  receives e - the event's details (passed on to the base class).
    // Postcondition: returns nothing - _area is the canvas area (when there is one), the window listens to its size, and
    //                is moved / made smaller so that it fits into it.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // Let the base class do its own work first
        base.OnAttachedToVisualTree(e);

        // Climb up the controls until the Canvas the windows float in (the workspace's list of windows)
        _area = this.FindAncestorOfType<Canvas>();

        // When the area gets smaller (the main window was made smaller), fit the window into it again
        if (_area is not null)
        {
            _area.SizeChanged += OnAreaSizeChanged;
        }

        // Fit it in now as well - a new window may be taller than a small area
        FitIntoArea();
    }

    // Purpose:       Runs when the window is taken off the screen (it was closed) - stops listening to the area.
    // Precondition:  receives e - the event's details (passed on to the base class).
    // Postcondition: returns nothing - the window no longer listens to the area and remembers no area.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // "-=" = stop listening - the area lives on after this window is gone, so it must not keep us in memory
        if (_area is not null)
        {
            _area.SizeChanged -= OnAreaSizeChanged;
            _area = null;
        }

        // Let the base class do its own work too
        base.OnDetachedFromVisualTree(e);
    }

    // Purpose:       Runs when the canvas area changed its size.
    // Precondition:  receives sender, e - the event's values (not used).
    // Postcondition: returns nothing - the window fits into the area's new size.
    private void OnAreaSizeChanged(object? sender, SizeChangedEventArgs e) => FitIntoArea();

    // Purpose:       Moves / shrinks the window so that it is inside the canvas area.
    // Precondition:  receives nothing (uses _area and the view model).
    // Postcondition: returns nothing - when both are known, the window is inside the area; otherwise nothing changes.
    private void FitIntoArea()
    {
        // "is { } x" = it is not null, and call it x. Without an area or a view model there is nothing to fit
        if (_area is { } area && ViewModel is { } viewModel)
        {
            // Bounds = the area's place and size on the screen; only the size is needed
            viewModel.FitInto(area.Bounds.Width, area.Bounds.Height);
        }
    }

    // Purpose:       Brings the window to the front when it is pressed anywhere (heard on the way down, see the constructor).
    // Precondition:  receives sender (not used); e - the press (not changed: the control under the mouse still gets it).
    // Postcondition: returns nothing - the window is in front of all the others.
    private void OnAnyPointerPressed(object? sender, PointerPressedEventArgs e) => ViewModel?.BringToFront();

    // Purpose:       Starts moving the window, when the title bar is pressed with the left button.
    // Precondition:  receives sender (not used); e - the press.
    // Postcondition: returns nothing - with the left button: the move started from here, the mouse is captured, and the
    //                press is used up. Any other button: nothing happens.
    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e) => StartDrag(DragMode.Move, e);

    // Purpose:       Starts resizing the window, when the corner handle is pressed with the left button.
    // Precondition:  receives sender (not used); e - the press.
    // Postcondition: returns nothing - with the left button: the resize started from here, the mouse is captured, and
    //                the press is used up. Any other button: nothing happens.
    private void OnResizeGripPointerPressed(object? sender, PointerPressedEventArgs e) => StartDrag(DragMode.Resize, e);

    // Purpose:       Starts a move or a resize: remembers where the mouse and the window were.
    // Precondition:  receives mode - Move or Resize; e - the press on the title bar or the corner.
    // Postcondition: returns nothing - with the left button, an area and a view model: _dragMode is mode, the start
    //                values are kept, the mouse is captured by the pressed control, and e is used up.
    //                Otherwise nothing changes.
    private void StartDrag(DragMode mode, PointerPressedEventArgs e)
    {
        // Only the left button, and only when we know the area and the window's values
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _area is null || ViewModel is not { } viewModel)
        {
            return;   // stop here
        }

        _dragMode = mode;                       // Move or Resize, from now until the button is released
        _dragStart = e.GetPosition(_area);      // where the mouse is, measured in the area (not in the window, which moves)
        _startLeft = viewModel.Left;            // the window's place and size now
        _startTop = viewModel.Top;
        _startWidth = viewModel.Width;
        _startHeight = viewModel.Height;

        // "Capture" = every mouse event comes to the pressed control until the button is released.
        // e.Source as IInputElement = the control that was pressed (the title bar / the corner, or something inside them)
        e.Pointer.Capture(e.Source as IInputElement);

        // Used up - the press does not travel further (e.g. it does not reach the canvas under the window)
        e.Handled = true;
    }

    // Purpose:       While the title bar / the corner is held: moves / resizes the window after the mouse.
    // Precondition:  receives sender (not used); e - the mouse move.
    // Postcondition: returns nothing - during a move the window's place = its place at the press + how far the mouse
    //                went; during a resize the same for its size (both kept inside the area by the view model).
    //                When nothing is held, nothing happens.
    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        // Nothing is held, or the window is not ready - nothing to do
        if (_dragMode == DragMode.None || _area is null || ViewModel is not { } viewModel)
        {
            return;   // stop here
        }

        // How far the mouse went since the press: now minus then ("Point - Point" = the distance, as a Vector)
        var delta = e.GetPosition(_area) - _dragStart;

        // The area's size - the limit for both kinds of drag
        var areaWidth = _area.Bounds.Width;
        var areaHeight = _area.Bounds.Height;

        // Move: the place follows the mouse. Resize: the size follows the mouse (the top-left corner stays)
        if (_dragMode == DragMode.Move)
        {
            viewModel.MoveTo(_startLeft + delta.X, _startTop + delta.Y, areaWidth, areaHeight);
        }
        else
        {
            viewModel.ResizeTo(_startWidth + delta.X, _startHeight + delta.Y, areaWidth, areaHeight);
        }

        // Used up - the canvas under the window does not see this move
        e.Handled = true;
    }

    // Purpose:       Ends a move / a resize when the button is released.
    // Precondition:  receives sender (not used); e - the release.
    // Postcondition: returns nothing - nothing is held any more, and the mouse is free again.
    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // Nothing was held - this release belongs to something else (a button, a box)
        if (_dragMode == DragMode.None)
        {
            return;   // stop here
        }

        _dragMode = DragMode.None;    // the drag is over
        e.Pointer.Capture(null);      // null = let the mouse go
        e.Handled = true;             // used up
    }

    // Purpose:       Ends a move / a resize when the mouse was taken away from us in the middle (e.g. another window
    //                came to the front of the screen).
    // Precondition:  receives sender, e - the event's values (not used).
    // Postcondition: returns nothing - nothing is held any more; the window stays where it got to.
    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => _dragMode = DragMode.None;
}
