using System;                                 // brings in Action<T> and ArgumentNullException
using CommunityToolkit.Mvvm.ComponentModel;   // brings in ObservableObject and [ObservableProperty] - properties that tell the screen when they change
using NetSim.Core.Devices;                    // brings in NetworkDevice - the device this window shows

namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 22.3: ONE floating settings window above the canvas - the "frame" around a device's Device Properties panel.
// It knows only the frame: where the window is (Left, Top), how big it is (Width, Height), and which window is on top
// (ZIndex). Everything INSIDE the window (name, IP settings, tables, ping...) is still DevicePropertiesViewModel,
// unchanged - only its container changed, from a panel stuck to the right edge to a window that can be moved.
// The workspace keeps one of these per open device (NetworkWorkspaceViewModel.DeviceWindows).
// "sealed" = nothing inherits from it; "partial" = CommunityToolkit writes the second half (the properties);
// ": ObservableObject" = it can tell the screen "this property changed"
public sealed partial class DeviceWindowViewModel : ObservableObject
{
    // The smallest size a window may get when it is resized - below it the sections no longer fit in a readable way
    public const double MinWidth = 300;    // units wide
    public const double MinHeight = 220;   // units high

    // The size a new window opens with - about the size of the old side panel
    public const double DefaultWidth = 340;    // units wide
    public const double DefaultHeight = 560;   // units high

    // What the workspace does when this window asks to come to the front (it gives it the highest ZIndex).
    // "readonly" = set once in the constructor, never replaced
    private readonly Action<DeviceWindowViewModel> _bringToFront;

    // The window's left edge, in units from the left edge of the canvas area. The view moves it while the title bar is dragged
    [ObservableProperty]
    private double _left;

    // The window's top edge, in units from the top edge of the canvas area
    [ObservableProperty]
    private double _top;

    // The window's width. The view changes it while the corner handle is dragged
    [ObservableProperty]
    private double _width = DefaultWidth;

    // The window's height
    [ObservableProperty]
    private double _height = DefaultHeight;

    // Which window is drawn on top: the higher the number, the closer to the front
    [ObservableProperty]
    private int _zIndex;

    // Purpose:       Builds the frame of one floating window around an already opened properties panel.
    // Precondition:  receives device - the device the window shows (not null); properties - its panel, already opened on
    //                that device (not null); left, top - where the window starts; zIndex - its place in the stack;
    //                bringToFront - what to do when the window asks to come to the front (not null).
    // Postcondition: returns nothing (a constructor) - the window holds the device, the panel, its place and its size.
    public DeviceWindowViewModel(
        NetworkDevice device,
        DevicePropertiesViewModel properties,
        double left,
        double top,
        int zIndex,
        Action<DeviceWindowViewModel> bringToFront)
    {
        // If any of them is missing (null), stop right away with a clear error
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(bringToFront);

        Device = device;               // which device this window belongs to (so a second double-click finds it)
        Properties = properties;       // the panel shown inside the window
        _left = left;                  // where it starts - the fields directly, a new window has nobody to tell yet
        _top = top;
        _zIndex = zIndex;              // its place in the stack
        _bringToFront = bringToFront;  // what "come to the front" does
    }

    // The device this window shows. Only "get" = never replaced: one window = one device
    public NetworkDevice Device { get; }

    // The Device Properties panel inside the window (step 9) - everything the user sees and changes in it
    public DevicePropertiesViewModel Properties { get; }

    // Purpose:       Asks the workspace to put this window in front of all the others (called by the view when the user
    //                clicks anywhere in the window).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the workspace gave this window the highest ZIndex.
    public void BringToFront() => _bringToFront(this);

    // Purpose:       Moves the window, so that it stays inside the canvas area.
    // Precondition:  receives left, top - the wanted place; areaWidth, areaHeight - the size of the canvas area now
    //                (0 or less = not known yet: the place is only kept from going below 0).
    // Postcondition: returns nothing - Left and Top hold the nearest place where the whole title bar can still be seen
    //                and grabbed again (it never leaves the area, so the window can't be "lost" outside it).
    public void MoveTo(double left, double top, double areaWidth, double areaHeight)
    {
        // How much of the window must stay inside the area on the right / bottom: a piece of the title bar
        const double visiblePart = 60;   // units

        // The furthest the window may go: the area minus the piece that must stay visible.
        // Math.Max(0, ...) = never below 0 (a very small area, or a size that is not known yet)
        var maxLeft = Math.Max(0, areaWidth - visiblePart);
        var maxTop = Math.Max(0, areaHeight - visiblePart);

        // Math.Clamp(value, min, max) = the value, pushed back between min and max.
        // When the area is not known yet (0), only "not below 0" is applied
        Left = areaWidth > 0 ? Math.Clamp(left, 0, maxLeft) : Math.Max(0, left);
        Top = areaHeight > 0 ? Math.Clamp(top, 0, maxTop) : Math.Max(0, top);
    }

    // Purpose:       Changes the window's size, between the smallest size and what is left of the canvas area.
    // Precondition:  receives width, height - the wanted size; areaWidth, areaHeight - the size of the canvas area now
    //                (0 or less = not known yet: only the smallest size is applied).
    // Postcondition: returns nothing - Width and Height are at least MinWidth / MinHeight, and the window does not grow
    //                past the right or bottom edge of the area.
    public void ResizeTo(double width, double height, double areaWidth, double areaHeight)
    {
        // The biggest size that still ends inside the area: from the window's left / top edge to the area's edge.
        // Math.Max(Min..., ...) = never smaller than the smallest size, even in a very small area
        var maxWidth = areaWidth > 0 ? Math.Max(MinWidth, areaWidth - Left) : double.MaxValue;
        var maxHeight = areaHeight > 0 ? Math.Max(MinHeight, areaHeight - Top) : double.MaxValue;

        // Push the wanted size between the smallest and the biggest allowed size
        Width = Math.Clamp(width, MinWidth, maxWidth);
        Height = Math.Clamp(height, MinHeight, maxHeight);
    }

    // Purpose:       Makes the window fit the canvas area again - after it was opened, or after the area got smaller
    //                (the main window was made smaller).
    // Precondition:  receives areaWidth, areaHeight - the size of the canvas area now (0 or less = not known: nothing is done).
    // Postcondition: returns nothing - the window is inside the area (moved back if needed) and not taller / wider than
    //                the space below / right of its top-left corner.
    public void FitInto(double areaWidth, double areaHeight)
    {
        // The size of the area is not known yet - nothing to fit into
        if (areaWidth <= 0 || areaHeight <= 0)
        {
            return;   // stop here
        }

        MoveTo(Left, Top, areaWidth, areaHeight);            // first the place (so the size below is measured from it)
        ResizeTo(Width, Height, areaWidth, areaHeight);      // then the size
    }
}
