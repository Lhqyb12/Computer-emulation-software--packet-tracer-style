using System;                              // brings in EventHandler, EventArgs, ArgumentNullException
using System.Collections.ObjectModel;      // brings in ObservableCollection<T> - a list that tells the screen when items are added / removed
using System.Globalization;                // brings in CultureInfo, NumberStyles - numbers read / written the same way on every computer (step 18)
using Avalonia.Threading;                  // brings in DispatcherTimer - a timer whose Tick runs on the UI thread (step 18)
using System.Linq;                         // brings in FirstOrDefault - "the first item that passes this test, or null" (step 10)
using CommunityToolkit.Mvvm.ComponentModel; // brings in [ObservableProperty] - writes a property that tells the screen when it changes
using CommunityToolkit.Mvvm.Input;         // brings in [RelayCommand] - turns a method into a Command a button can call
using NetSim.Application.Canvas;           // brings in ICanvasItemsState - tells us when devices are moved / renamed / removed
using NetSim.Application.Services;         // brings in IDeviceService (rename) and IConnectionService (tells us when cables change)
using NetSim.Application.Common;           // brings in OperationResult - a "success / failure + why" answer (step 24)
using NetSim.Application.State;            // brings in IApplicationState - the open network
using NetSim.Core.Devices;                 // brings in NetworkDevice and DeviceTypeRegistry (the kinds' screen names)
using NetSim.Core.Networking;              // brings in NetworkInterface and InterfaceType (step 10)
using NetSim.Core.Routing;                 // brings in RouteKind - connected or static (step 21)
using NetSim.Core.Switching;               // brings in SwitchPortMode, VlanIds - Access / Trunk, VLAN numbers (step 22)
using NetSim.Core.Dns;                     // brings in DnsName (step 24)
using NetSim.UI.Common;                    // brings in ViewModelBase - the base class of every screen part

namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// The Device Properties panel (step 9): opens on the right side when the user double-clicks a device, and shows that
// device - its name (which can be changed here), its kind, and the list of its ports.
// Taken from the reference project's DevicePropertiesViewModel (about 1,600 lines there - with power, VLANs, routing, DNS
// and more from later steps). Here: only what steps 9-10 need. Two changes:
//   1. There it showed whatever device was SELECTED; here it opens on a DOUBLE-CLICK (like Packet Tracer) and has a Close button.
//   2. Renaming goes only through DeviceService.RenameDevice - the reference also renamed the canvas item and marked the
//      project unsaved by itself, which DeviceService already does (step 2).
// "sealed" = nothing inherits from it; "partial" = CommunityToolkit writes a second half (properties and commands)
public sealed partial class DevicePropertiesViewModel : ViewModelBase
{
    // The things this panel works with. "readonly" = set once in the constructor, never replaced
    private readonly IApplicationState _applicationState;     // the open network
    private readonly IDeviceService _deviceService;           // renames the device (and marks the project unsaved)
    private readonly IConnectionService _connectionService;   // tells us when a cable is added / removed
    private readonly ICanvasItemsState _itemsState;           // tells us when a device is renamed / removed
    private readonly ISimulationService _simulation;          // step 17: sends the test message

    // The device whose properties are shown, or null when the panel is closed
    private NetworkDevice? _device;

    // Is the panel open? [ObservableProperty] = CommunityToolkit writes a public "IsOpen" property for this field, which
    // tells the screen every time it changes (the panel appears / disappears)
    [ObservableProperty]
    private bool _isOpen;

    // The name in the name box. The box is bound TwoWay, so typing changes this; "Apply" sends it to DeviceService
    [ObservableProperty]
    private string _deviceName = string.Empty;

    // The device's kind as text, e.g. "Router" (shown under the name)
    [ObservableProperty]
    private string _deviceTypeText = string.Empty;

    // Step 12: what the device does in a network - its own answer to NetworkDevice.RoleDescription (shown under its kind)
    [ObservableProperty]
    private string _deviceRoleText = string.Empty;

    // Step 12: one line that sums up the device's ports, e.g. "8 ports · 2 up · 5 down · 1 off · 6 free" (above the port cards)
    [ObservableProperty]
    private string _portSummaryText = string.Empty;

    // Why the new name was refused (e.g. "A device named 'PC0' already exists."), or null when there is no problem
    [ObservableProperty]
    private string? _nameError;

    // ----- IP settings (step 10) -----

    // Can this device have IP addresses at all? false for a switch - it passes frames by MAC address only, so the
    // IP SETTINGS section is hidden for it
    [ObservableProperty]
    private bool _canConfigureIPv4;

    // Does this device use a default gateway? Only end devices (PC, laptop, server) - a router does not need one per port,
    // it IS the gateway of the others. When false, the Gateway box is hidden
    [ObservableProperty]
    private bool _usesDefaultGateway;

    // The port picked in the IP SETTINGS list (one of IPv4Ports), or null when there is none.
    // When it changes, OnSelectedPortChanged (below) fills the three boxes with that port's values
    [ObservableProperty]
    private DeviceInterfaceItem? _selectedPort;

    // The three boxes. Bound TwoWay, so typing changes them; "Apply" (part 10.9) reads, checks and sends them.
    // Plain text, not IPv4Address - the user may type something that is not an address yet ("192.168.")
    [ObservableProperty]
    private string _addressInput = string.Empty;       // e.g. "192.168.1.10"

    [ObservableProperty]
    private string _subnetMaskInput = string.Empty;    // e.g. "255.255.255.0"

    [ObservableProperty]
    private string _defaultGatewayInput = string.Empty;   // e.g. "192.168.1.1", or empty for "no gateway"

    // Step 24: the "DNS Server" box of IP SETTINGS (end devices) - e.g. "192.168.10.50", or empty for "none"
    [ObservableProperty]
    private string _dnsServerInput = string.Empty;

    // Why the IP settings were refused (e.g. "The default gateway ... is not in this port's network"), or null
    [ObservableProperty]
    private string? _addressError;

    // Step 11: why turning a port on / off was refused, or null (shown under the PORTS title)
    [ObservableProperty]
    private string? _portError;

    // ----- The MAC address table (step 18) - shown only for a switch -----

    // Is the shown device a switch? true = the MAC ADDRESS TABLE section is visible
    [ObservableProperty]
    private bool _isSwitch;

    // Has the table at least one line? false = the panel shows "The switch has not learned any address yet" instead
    [ObservableProperty]
    private bool _hasMacTableRows;

    // The aging time box, in seconds. Plain text - the user may type something that is not a number yet
    [ObservableProperty]
    private string _macAgingInput = string.Empty;

    // Why the aging time was refused, or null
    [ObservableProperty]
    private string? _macAgingError;

    // The table's lines (MacTableRow - text only). Filled again by RefreshMacTable
    public ObservableCollection<MacTableRow> MacTableRows { get; } = [];

    // ----- ARP (step 19) - shown for a device that speaks IP (PC, laptop, server, router) -----

    // Does the shown device speak IP (IArpDevice)? true = the ARP section is visible
    [ObservableProperty]
    private bool _hasArp;

    // The "IP address" box of "Find MAC (ARP)". Plain text - checked only when the button is pressed
    [ObservableProperty]
    private string _arpTargetInput = string.Empty;

    // Why "Find MAC (ARP)" was refused (e.g. "...is in another network, and no default gateway is set"), or null
    [ObservableProperty]
    private string? _arpError;

    // Has the ARP table at least one line? false = the panel says "No addresses learned yet" instead
    [ObservableProperty]
    private bool _hasArpTableRows;

    // The ARP table's lines (ArpTableRow - text only). Filled again by RefreshArpTable
    public ObservableCollection<ArpTableRow> ArpTableRows { get; } = [];

    // ----- PING (step 20) - shown for a device that sends IP packets (PC, laptop, server, router) -----

    // Can the shown device ping (IIpDevice)? true = the PING section is visible
    [ObservableProperty]
    private bool _hasPing;

    // The "IP address" box of "Ping". Plain text - checked only when the button is pressed
    [ObservableProperty]
    private string _pingTargetInput = string.Empty;

    // Why "Ping" was refused (e.g. "...is in another network, and no default gateway is set"), or null
    [ObservableProperty]
    private string? _pingError;

    // What the device's last ping wrote so far - its lines, one under the other (empty = it has not pinged yet)
    [ObservableProperty]
    private string _pingOutput = string.Empty;

    // Is there anything to show in the results box? false = the box is hidden
    [ObservableProperty]
    private bool _hasPingOutput;

    // Is a ping of the shown device still running? true = the Ping button is off until it ends
    [ObservableProperty]
    private bool _isPinging;

    // ----- VLAN SETTINGS (step 22) - shown for a switch -----

    // The switch's ports that can get VLAN settings (the same lines as the PORTS cards). Filled by LoadInterfaces
    public ObservableCollection<DeviceInterfaceItem> VlanPorts { get; } = [];

    // The port picked in VLAN SETTINGS. Picking another one shows its settings (OnSelectedVlanPortChanged)
    [ObservableProperty]
    private DeviceInterfaceItem? _selectedVlanPort;

    // Access (0) or Trunk (1) - the place in the mode list. "NotifyPropertyChangedFor" = when it changes, the screen is
    // also told that IsTrunkMode changed (it is worked out from it)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTrunkMode))]
    private int _vlanModeIndex;

    // true while Trunk is picked - the screen shows the "allowed VLANs" box instead of the "VLAN" box
    public bool IsTrunkMode => VlanModeIndex == 1;

    // The "VLAN" box (Access) and the "allowed VLANs" box (Trunk). Plain text - checked only when Apply is pressed
    [ObservableProperty]
    private string _accessVlanInput = "1";

    [ObservableProperty]
    private string _trunkAllowedInput = "all";

    // Why Apply was refused, or null
    [ObservableProperty]
    private string? _vlanError;

    // ----- DHCP client of a PC (step 23) - in IP SETTINGS, for a PC, laptop or server -----

    // Static (0) or DHCP (1) for the port picked in IP SETTINGS. Changing it calls the service
    // (OnIpModeIndexChanged) - except while the panel itself fills it in (_isLoadingIpMode).
    // "NotifyPropertyChangedFor" = the screen is also told that IsDhcpMode changed
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDhcpMode))]
    private int _ipModeIndex;

    // true while the picked port gets its address from DHCP - the address boxes are read-only, Renew is shown
    public bool IsDhcpMode => IpModeIndex == 1;

    // Where the picked DHCP port is ("Got 192.168.10.10 from ... Lease ends in ... s."), or null for Static
    [ObservableProperty]
    private string? _dhcpStatusText;

    // true only while FillIPv4Inputs fills IpModeIndex from the port - so that is not taken as a user change
    private bool _isLoadingIpMode;

    // The ports' addresses as one text, the last time the timer looked - when a DHCP client changes an address (no
    // service event is raised for that), the cards and the boxes are refreshed
    private string _lastAddressesSignature = string.Empty;

    // ----- DHCP server of a router (step 23) -----

    // The router's pools, as text rows (with the pool's name, for Remove). Filled by RefreshDhcpServer
    public ObservableCollection<DhcpPoolRow> DhcpPoolRows { get; } = [];

    // The leases the router handed out, as text rows. Read again every half second
    public ObservableCollection<DhcpBindingRow> DhcpBindingRows { get; } = [];

    // Has the router handed out at least one address? false = the panel says "No address handed out yet"
    [ObservableProperty]
    private bool _hasDhcpBindings;

    // The boxes of "Add pool". Plain text - checked only when Add is pressed. Mask /24 and a one-day lease to start with
    [ObservableProperty] private string _poolNameInput = string.Empty;
    [ObservableProperty] private string _poolNetworkInput = string.Empty;
    [ObservableProperty] private string _poolMaskInput = "255.255.255.0";
    [ObservableProperty] private string _poolGatewayInput = string.Empty;
    [ObservableProperty] private string _poolDnsInput = string.Empty;
    [ObservableProperty] private string _poolExcludedFromInput = string.Empty;
    [ObservableProperty] private string _poolExcludedToInput = string.Empty;
    [ObservableProperty] private string _poolLeaseMinutesInput = "1440";

    // Why adding (or removing) a pool was refused, or null
    [ObservableProperty]
    private string? _dhcpPoolError;

    // ----- DNS (step 24) - the DNS client of a PC / laptop / server, and the DNS server of a Server -----

    // Does the shown device look names up (a PC, laptop or server)? true = the DNS section is visible
    [ObservableProperty]
    private bool _hasDnsClient;

    // The "Find address (DNS)" box, how the last lookup went, and why it was refused
    [ObservableProperty] private string _lookupNameInput = string.Empty;
    [ObservableProperty] private string? _lookupStatusText;
    [ObservableProperty] private string? _lookupError;

    // The DNS cache's lines, and whether there are any
    public ObservableCollection<DnsCacheRow> DnsCacheRows { get; } = [];
    [ObservableProperty] private bool _hasDnsCacheRows;

    // Is the shown device a Server? true = the DNS SERVER section is visible
    [ObservableProperty]
    private bool _isServerDevice;

    // The Server's records, and the boxes of "Add record" ("Remember for" in seconds - 300 = 5 minutes)
    public ObservableCollection<DnsRecordRow> DnsRecordRows { get; } = [];
    [ObservableProperty] private string _recordNameInput = string.Empty;
    [ObservableProperty] private string _recordAddressInput = string.Empty;
    [ObservableProperty] private string _recordRememberInput = "300";
    [ObservableProperty] private string? _dnsRecordError;

    // ----- WEB (step 25) - the browser and TCP connections of a PC / laptop / server, and the web server of a Server -----

    // Does the shown device have a web browser (a PC, laptop or server)? true = the WEB BROWSER section is visible
    [ObservableProperty]
    private bool _hasWebBrowser;

    // The address box, why "Go" was refused, what the browser wrote, and the page that arrived
    [ObservableProperty] private string _browserAddressInput = "http://";
    [ObservableProperty] private string? _browserError;
    [ObservableProperty] private string _browserOutput = string.Empty;
    [ObservableProperty] private bool _hasBrowserOutput;
    [ObservableProperty] private string? _browserPageText;
    [ObservableProperty] private bool _hasBrowserPage;

    // Is a page of the shown device still opening? true = the Go button is off until it ends
    [ObservableProperty]
    private bool _isBrowsing;

    // The device's TCP connections (like "netstat"), and whether there are any
    public ObservableCollection<TcpConnectionRow> TcpConnectionRows { get; } = [];
    [ObservableProperty] private bool _hasTcpConnectionRows;

    // The Server's pages, and the boxes of "Add page"
    public ObservableCollection<WebPageRow> WebPageRows { get; } = [];
    [ObservableProperty] private string _pagePathInput = "/";
    [ObservableProperty] private string _pageTextInput = string.Empty;
    [ObservableProperty] private string? _webPageError;

    // ----- SUBINTERFACES (step 22.2) - shown for a router -----

    // The router's physical Ethernet ports - the ones a subinterface can be added to. Filled by LoadInterfaces
    public ObservableCollection<DeviceInterfaceItem> SubinterfaceParents { get; } = [];

    // The physical port picked for "Add subinterface"
    [ObservableProperty]
    private DeviceInterfaceItem? _selectedSubinterfaceParent;

    // The "VLAN" box of "Add subinterface". Plain text - checked only when Add is pressed
    [ObservableProperty]
    private string _subinterfaceVlanInput = string.Empty;

    // Why adding (or removing) a subinterface was refused, or null
    [ObservableProperty]
    private string? _subinterfaceError;

    // ----- ROUTING TABLE (step 21) - shown for a router -----

    // Is the shown device a router? true = the ROUTING TABLE section is visible
    [ObservableProperty]
    private bool _isRouter;

    // The table's lines (RouteRow - text only, plus the static route for Remove). Filled again by RefreshRoutingTable
    public ObservableCollection<RouteRow> RouteRows { get; } = [];

    // The three boxes of "Add static route". Plain text - checked only when the button is pressed.
    // The mask starts as 255.255.255.0 - the most common one
    [ObservableProperty]
    private string _routeNetworkInput = string.Empty;

    [ObservableProperty]
    private string _routeMaskInput = "255.255.255.0";

    [ObservableProperty]
    private string _routeNextHopInput = string.Empty;

    // Why adding (or removing) a route was refused, or null
    [ObservableProperty]
    private string? _routeError;

    // The router's "IP routing" box (on = it passes packets between networks). Changing it calls the service
    // (OnIpRoutingEnabledChanged) - except while the panel itself fills it in (_isLoadingRouting)
    [ObservableProperty]
    private bool _ipRoutingEnabled;

    // true only while ShowRoutingSection fills IpRoutingEnabled from the router - so that is not taken as a user change
    private bool _isLoadingRouting;

    // ----- RIP (step 25.2) - shown for a router -----

    // One row per network of the router: its text, and whether RIP is on for it. Filled again by RefreshRip
    public ObservableCollection<ProtocolNetworkRow> ProtocolNetworkRows { get; } = [];

    // Does the router have any network RIP can work on? (false = a line says "give a port an IP address first")
    [ObservableProperty]
    private bool _hasRipNetworks;

    // Why turning RIP on / off was refused, or null
    [ObservableProperty]
    private string? _ripError;

    // Step 25.3: the router's loop protection box. Changing it calls the service (OnRipLoopProtectionChanged) - except while
    // the panel itself fills it in (_isLoadingRouting)
    [ObservableProperty]
    private bool _ripLoopProtection;

    // Step 25.4: the demo mode box (every time 6 times shorter) - like the loop protection box
    [ObservableProperty]
    private bool _ripFastTimers;

    // Step 25.4: one line per RIP neighbor - who, behind which port, how long ago it spoke. Filled again by RefreshRip
    public ObservableCollection<string> RipNeighborLines { get; } = [];

    // Step 25.4: does the router hear any RIP neighbor? (false = a line says "no neighbor yet")
    [ObservableProperty]
    private bool _hasRipNeighbors;

    // ----- OSPF (step 25.7) - shown for a router -----

    // One box per network of the router (the same rows as RIP's)
    public ObservableCollection<ProtocolNetworkRow> OspfNetworkRows { get; } = [];

    // The Router ID line, e.g. "Router ID: 10.0.13.1 (automatic - the highest address)"
    [ObservableProperty]
    private string _ospfRouterIdText = string.Empty;

    // The box for typing a Router ID (empty + Apply = automatic again)
    [ObservableProperty]
    private string _ospfRouterIdInput = string.Empty;

    // One line per port with an address: its cost, and whether it was typed
    public ObservableCollection<string> OspfCostLines { get; } = [];

    // The ports a cost can be typed for (their full names), the one picked, and the typed cost
    public ObservableCollection<string> OspfPortNames { get; } = [];

    [ObservableProperty]
    private string? _ospfSelectedPortName;

    [ObservableProperty]
    private string _ospfCostInput = string.Empty;

    // The neighbors and the map - one line each
    public ObservableCollection<string> OspfNeighborLines { get; } = [];
    public ObservableCollection<string> OspfDatabaseLines { get; } = [];

    [ObservableProperty]
    private bool _hasOspfNeighbors;

    [ObservableProperty]
    private bool _hasOspfDatabase;

    // Why an OSPF change was refused, or null
    [ObservableProperty]
    private string? _ospfError;

    // Reads the shown device's live sections again every half second (the switch's MAC table - step 18; the ARP table -
    // step 19; the ping's lines - step 20; the routing table - step 21: a cable unplugged removes its connected line) -
    // so new lines appear, ages go up, and old lines disappear by themselves. It runs only while one of them is shown.
    // A DispatcherTimer runs its Tick on the UI thread - the thread the tables belong to
    private readonly DispatcherTimer _tablesTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    // The port lines (one DeviceInterfaceItem per port). "= []" = it starts empty and is never replaced - only filled again
    public ObservableCollection<DeviceInterfaceItem> Interfaces { get; } = [];

    // Step 10: the ports that can have an IP address - the choices of the IP SETTINGS list. The same lines as in
    // Interfaces, without the Console port (a management cable, not a network port - it never has an address)
    public ObservableCollection<DeviceInterfaceItem> IPv4Ports { get; } = [];

    // True only while LoadInterfaces rebuilds the lists. Emptying a list also empties the screen's choice for a moment -
    // this flag tells OnSelectedPortChanged "ignore that, it is only the reload" so the boxes keep what the user typed
    private bool _isReloading;

    // Purpose:       Builds the panel (closed) and starts listening to the changes that may affect the device it shows.
    // Precondition:  receives applicationState - the open network; deviceService - renames devices;
    //                connectionService - tells when cables change; itemsState - tells when devices change;
    //                simulation - sends the test message (step 17)
    //                (all passed in by the DI container; none may be null).
    // Postcondition: returns nothing (a constructor) - the panel is closed and listens to the three events until Detach().
    public DevicePropertiesViewModel(
        IApplicationState applicationState,
        IDeviceService deviceService,
        IConnectionService connectionService,
        ICanvasItemsState itemsState,
        ISimulationService simulation)
    {
        // If any of them is missing (null), stop right away with a clear error
        ArgumentNullException.ThrowIfNull(applicationState);
        ArgumentNullException.ThrowIfNull(deviceService);
        ArgumentNullException.ThrowIfNull(connectionService);
        ArgumentNullException.ThrowIfNull(itemsState);
        ArgumentNullException.ThrowIfNull(simulation);   // step 17

        _applicationState = applicationState;     // keep the open network
        _deviceService = deviceService;           // keep the device rules
        _connectionService = connectionService;   // keep the cable rules
        _itemsState = itemsState;                 // keep the canvas positions
        _simulation = simulation;                 // step 17: keep the simulation

        // "+=" = start listening. Each event runs the named method below
        _applicationState.CurrentNetworkChanged += OnCurrentNetworkChanged;   // another project opened / closed -> close the panel
        _connectionService.ConnectionsChanged += OnConnectionsChanged;        // a cable added / removed -> the "connected to" texts change
        _itemsState.ItemsChanged += OnItemsChanged;                           // the device may have been removed -> close the panel
        _deviceService.InterfacesChanged += OnInterfacesChanged;              // step 10: a port's address / gateway changed -> show it
        _tablesTimer.Tick += OnTablesTimerTick;                               // steps 18-19: every half second -> read the tables again
    }

    // Purpose:       Opens the panel on one device (called on a double-click on the canvas).
    // Precondition:  receives device - the device to show (not null).
    // Postcondition: returns nothing - the panel is open and shows this device's name, kind and ports.
    public void Open(NetworkDevice device)
    {
        // If no device was passed in (null), stop right away with a clear error
        ArgumentNullException.ThrowIfNull(device);

        _device = device;                                                         // remember which device is shown
        DeviceName = device.Name;                                                 // its name, into the name box
        DeviceTypeText = DeviceTypeRegistry.Get(device.DeviceType).DisplayName;   // its kind's screen name (step 1's registry), e.g. "PC"
        DeviceRoleText = device.RoleDescription;                                  // step 12: the device answers for itself (polymorphism)
        NameError = null;                                                         // no old error from another device
        PortError = null;                                                         // step 11: nor an old port error
        CanConfigureIPv4 = device.CanHaveIPv4Address;                             // step 12: the device answers (Switch says false)
        UsesDefaultGateway = device.UsesDefaultGateway;                           // step 12: the device answers (EndDevice says true)
        LoadInterfaces();                                                         // build its port lines
        ShowTableSections();                                                      // steps 18-19: the MAC table (switch) / ARP (IP devices)
        IsOpen = true;                                                            // show the panel
    }

    // Purpose:       Closes the panel (its X button, Escape, or when the device / the network is gone).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the panel is hidden and remembers no device.
    // [RelayCommand] = CommunityToolkit also makes "CloseCommand", which the X button calls
    [RelayCommand]
    private void Close()
    {
        _device = null;          // no device is shown any more
        LoadInterfaces();        // _device is null now -> empties both port lists and the three IP boxes (step 10)
        ShowTableSections();     // steps 18-19: _device is null now -> hides the MAC table and ARP, and stops the timer
        NameError = null;        // no error
        IsOpen = false;          // hide the panel
    }

    // Purpose:       The "Apply" button next to the name box - renames the device.
    // Precondition:  receives nothing (uses the name typed in DeviceName).
    // Postcondition: returns nothing - the device (and its label on the canvas) has the new name, or NameError says why not.
    [RelayCommand]
    private void ApplyName()
    {
        // No device shown - nothing to rename
        if (_device is null)
        {
            return;   // stop here
        }

        // Rename through DeviceService - step 2's one door: it checks the name (not empty, not taken), renames the device
        // in the network AND on the canvas, and marks the project unsaved. It hands back a result: success or failure + why
        var result = _deviceService.RenameDevice(_device, DeviceName);

        if (result.IsSuccess)
        {
            NameError = null;              // no problem
            DeviceName = _device.Name;     // show the name exactly as it was saved (e.g. without spaces at its ends)
        }
        else
        {
            NameError = result.ErrorMessage;   // show why it was refused, under the name box
        }
    }
    // Purpose:       The "Apply" button of IP SETTINGS - gives the picked port the typed address and mask, and (on end
    //                devices) the typed default gateway.
    // Precondition:  receives nothing (uses SelectedPort and the three boxes).
    // Postcondition: returns nothing - the port has the new settings and the boxes show them as saved, or AddressError
    //                says what is wrong (then nothing was saved - except when only the gateway was refused, which it says).
    // [RelayCommand] = CommunityToolkit also makes "ApplyIPv4Command", which the Apply button calls
    [RelayCommand]
    private void ApplyIPv4()
    {
        // "is not { } port" = no port is picked - nothing to apply; otherwise keep the picked line in "port"
        if (SelectedPort is not { } port)
        {
            return;   // stop here
        }

        // ----- 1. Turn the typed text into values (parts 10.1, 10.2). Nothing is changed before all of them pass -----

        // TryParse = "is this text an address?" - true + the address in "address", or false.
        // "!" = NOT: the text is NOT an address -> say so and stop
        if (!IPv4Address.TryParse(AddressInput, out var address))
        {
            AddressError = "Type the IP address as four numbers from 0 to 255 with dots, e.g. 192.168.1.10.";
            return;
        }

        // The same for the mask - SubnetMask.TryParse also refuses a mask whose 1-bits are not all on the left
        if (!SubnetMask.TryParse(SubnetMaskInput, out var subnetMask))
        {
            AddressError = "Type a valid subnet mask, e.g. 255.255.255.0.";
            return;
        }

        // The gateway: null = "no gateway" (an empty box). "IPv4Address?" = an address or null
        IPv4Address? gateway = null;

        // Only end devices use a gateway, and only when something was typed. IsNullOrWhiteSpace = empty or only spaces
        if (UsesDefaultGateway && !string.IsNullOrWhiteSpace(DefaultGatewayInput))
        {
            // Something was typed but it is not an address -> say so and stop (still nothing changed)
            if (!IPv4Address.TryParse(DefaultGatewayInput, out var parsedGateway))
            {
                AddressError = "Type the default gateway as an IP address, e.g. 192.168.1.1 - or leave it empty for none.";
                return;
            }

            gateway = parsedGateway;   // a real address - keep it
        }

        // ----- 2. Send them to the device service - the address FIRST, because the gateway is checked against it -----

        // The service checks the rules (part 10.3 - e.g. not the network address), saves, marks "unsaved" and rings
        // InterfacesChanged - so the port cards are rebuilt before this line even returns
        var result = _deviceService.SetInterfaceIPv4Configuration(port.Interface, address, subnetMask);

        // Refused - show why (the address was NOT saved, and the gateway was not touched)
        if (!result.IsSuccess)
        {
            AddressError = result.ErrorMessage;
            return;
        }

        // On an end device: set the gateway, or remove it when the box was empty (gateway = null)
        if (UsesDefaultGateway)
        {
            result = _deviceService.SetInterfaceIPv4DefaultGateway(port.Interface, gateway);

            // Refused (e.g. not in the port's network). The address IS already saved - say so, so the user is not confused
            if (!result.IsSuccess)
            {
                AddressError = $"The address was saved, but not the default gateway: {result.ErrorMessage}";
                return;
            }
        }

        // Step 24: on an end device - its DNS server (empty box = none). Like the gateway: the address IS saved already
        if (UsesDefaultGateway)
        {
            if (!TryParseOptionalAddress(DnsServerInput, out var dns))
            {
                AddressError = "The address was saved, but the DNS server must be an IP address, e.g. 192.168.10.50 - or empty.";
                return;
            }

            result = _deviceService.SetInterfaceDnsServer(port.Interface, dns);
            if (!result.IsSuccess)
            {
                AddressError = $"The address was saved, but not the DNS server: {result.ErrorMessage}";
                return;
            }
        }

        // ----- 3. Everything was saved - show the values exactly as saved (e.g. "192.168.001.010" -> "192.168.1.10") -----
        FillIPv4Inputs();   // also clears AddressError
    }

    // Purpose:       The "Clear" button of IP SETTINGS - removes the picked port's address, mask and gateway.
    // Precondition:  receives nothing (uses SelectedPort).
    // Postcondition: returns nothing - the port has no address and no gateway and the boxes are empty, or AddressError says why not.
    // [RelayCommand] = CommunityToolkit also makes "ClearIPv4Command", which the Clear button calls
    [RelayCommand]
    private void ClearIPv4()
    {
        // No port picked - nothing to clear
        if (SelectedPort is not { } port)
        {
            return;   // stop here
        }

        // The service removes the address AND the gateway (part 10.4), marks "unsaved" and rings InterfacesChanged
        var result = _deviceService.ClearInterfaceIPv4Configuration(port.Interface);

        // Step 24: and the typed DNS server, on an end device
        if (result.IsSuccess && UsesDefaultGateway)
            result = _deviceService.SetInterfaceDnsServer(port.Interface, null);

        if (result.IsSuccess)
        {
            FillIPv4Inputs();                     // the boxes become empty (the port has nothing now), the error is cleared
        }
        else
        {
            AddressError = result.ErrorMessage;   // show why it was refused
        }
    }

    // Purpose:       The on / off button on a port card (step 11) - turns that port off if it is on, or on if it is off.
    // Precondition:  receives port - the card's line (the button sends its own line - see CommandParameter in the view);
    //                null does nothing.
    // Postcondition: returns nothing - the port is switched (the service rings InterfacesChanged, so the cards are rebuilt
    //                and the canvas lights redraw), or PortError says why not.
    // [RelayCommand] on a method WITH a parameter = CommunityToolkit makes "TogglePortCommand", and the value the button
    // sends (CommandParameter) arrives here as "port"
    [RelayCommand]
    private void TogglePort(DeviceInterfaceItem? port)
    {
        // Nothing was sent - nothing to switch
        if (port is null)
        {
            return;   // stop here
        }

        // Ask the service to switch it: "!port.IsEnabled" = the OPPOSITE of its state now (on -> false = turn off;
        // off -> true = turn on). port.Interface = the real port behind the line (part 10.7)
        var result = _deviceService.SetInterfaceEnabled(port.Interface, !port.IsEnabled);

        // "a ? b : c" = success -> no error; failure -> the service's message
        PortError = result.IsSuccess ? null : result.ErrorMessage;
    }

    // Purpose:       Step 17 - the "Send test message" button: the shown device sends a test message to everyone
    //                (broadcast), out of every port that is on and has a cable.
    // Precondition:  receives nothing. A device should be shown.
    // Postcondition: returns nothing. The frames are on their way - who receives them appears in the workspace's status
    //                line as they arrive; or PortError says why nothing could be sent (e.g. no cable).
    // [RelayCommand] = CommunityToolkit makes "SendTestFrameCommand", which the button calls
    [RelayCommand]
    private void SendTestFrame()
    {
        // No device is shown - nothing to send from
        if (_device is null)
            return;

        // Ask the simulation to send it, and show why when it can't ("? :" = success -> no error; failure -> the reason)
        var result = _simulation.SendTestFrame(_device);
        PortError = result.IsSuccess ? null : result.ErrorMessage;
    }
    
    // Purpose:       Stops listening to the shared states, when the workspace screen is left.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the panel no longer reacts to them (so it can be freed from memory).
    public void Detach()
    {
        // "-=" = stop listening - exactly the three "+=" from the constructor
        _applicationState.CurrentNetworkChanged -= OnCurrentNetworkChanged;
        _connectionService.ConnectionsChanged -= OnConnectionsChanged;
        _itemsState.ItemsChanged -= OnItemsChanged;
        _deviceService.InterfacesChanged -= OnInterfacesChanged;   // step 10
        _tablesTimer.Stop();                                       // steps 18-19: the timer must not go on after the screen is left
        _tablesTimer.Tick -= OnTablesTimerTick;
    }

    // ----- The live sections of the shown device (steps 18-20) -----

    // Purpose:       Shows or hides the MAC ADDRESS TABLE section (switch), and the PING and ARP sections (IP devices) for
    //                the shown device, and runs the timer only while one of them is shown.
    // Precondition:  receives nothing (uses the shown device).
    // Postcondition: returns nothing. Each section is visible and filled, or hidden and empty; the timer runs only when
    //                a section is visible.
    private void ShowTableSections()
    {
        ShowMacTableSection();   // step 18
        ShowArpSection();        // step 19
        ShowPingSection();       // step 20
        ShowRoutingSection();    // step 21
        ShowDnsSections();       // step 24
        ShowWebSections();       // step 25

        // "||" = OR: a section is shown -> refresh it every half second; none -> no need for the timer
        if (IsSwitch || HasArp || HasPing || IsRouter)
            _tablesTimer.Start();
        else
            _tablesTimer.Stop();
    }

    // Purpose:       The timer's tick - every half second while a live section is shown.
    // Precondition:  receives sender, e - the event's values (not used). On the UI thread.
    // Postcondition: returns nothing - the sections on the screen are up to date (each Refresh does nothing for the wrong
    //                device).
    private void OnTablesTimerTick(object? sender, EventArgs e)
    {
        RefreshMacTable();
        RefreshArpTable();
        RefreshPing();           // step 20: new lines of a running ping
        RefreshRoutingTable();   // step 21: connected lines come and go with the cables; step 25.2: so do learned ones
        RefreshRip();            // step 25.2: the networks RIP can be turned on for
        RefreshOspf();           // step 25.7: OSPF's neighbors, map and costs
        RefreshDhcpClient();     // step 23: a DHCP client may have set / taken off an address
        RefreshDhcpServer();     // step 23: the router's leases
        RefreshDns();            // step 24: the last lookup, the DNS cache, a Server's records
        RefreshWeb();            // step 25: the browser's lines and page, the TCP connections, a Server's pages
    }

    // ----- The MAC address table (step 18) -----

    // Purpose:       Shows or hides the MAC ADDRESS TABLE section for the shown device.
    // Precondition:  receives nothing (uses the shown device).
    // Postcondition: returns nothing. For a switch: the section is visible, the aging box holds its aging time, and the
    //                lines are read. Otherwise (another device, or the panel closed): hidden, and no lines.
    private void ShowMacTableSection()
    {
        MacAgingError = null;   // no old error from another device

        // "is Switch networkSwitch" = the shown device IS a switch - keep it as a Switch in "networkSwitch"
        if (_device is Switch networkSwitch)
        {
            IsSwitch = true;
            MacAgingInput = networkSwitch.MacAgingTimeSeconds.ToString(CultureInfo.InvariantCulture);   // e.g. "300"
            RefreshMacTable();
        }
        else
        {
            IsSwitch = false;
            MacTableRows.Clear();
            HasMacTableRows = false;
        }
    }

    // Purpose:       Reads the shown switch's MAC table again, and shows it.
    // Precondition:  receives nothing (uses the shown device). On the UI thread.
    // Postcondition: returns nothing - MacTableRows holds one row per line that is still true (nothing is rebuilt when the
    //                rows are the same as before, so the screen does not flicker); HasMacTableRows says if there are any.
    private void RefreshMacTable()
    {
        // Not a switch - nothing to read
        if (_device is not Switch networkSwitch)
            return;

        var now = _simulation.SimulationTime;   // the simulation time - the ages are counted from it

        // Turn each line into text. "(int)" = whole seconds only; "now - LastSeen" = how long ago it was last heard from
        var rows = _simulation.GetMacTable(networkSwitch)
            .Select(e => new MacTableRow(
                e.Vlan.ToString(CultureInfo.InvariantCulture),   // step 22
                e.MacAddress.ToString(),
                e.Port.ShortName,
                $"{(int)(now - e.LastSeen).TotalSeconds}s"))
            .ToList();

        // The same rows as on the screen? (records compare by value) - then leave the list alone
        if (rows.SequenceEqual(MacTableRows))
            return;

        MacTableRows.Clear();
        foreach (var row in rows)
            MacTableRows.Add(row);

        HasMacTableRows = MacTableRows.Count > 0;
    }

    // Purpose:       The "Clear table" button - empties the shown switch's MAC table.
    // Precondition:  receives nothing. A switch should be shown.
    // Postcondition: returns nothing - the table is empty (the switch learns again from the next frames).
    // [RelayCommand] = CommunityToolkit makes "ClearMacTableCommand", which the button calls
    [RelayCommand]
    private void ClearMacTable()
    {
        if (_device is not Switch networkSwitch)
            return;

        _simulation.ClearMacTable(networkSwitch);
        RefreshMacTable();   // show it empty at once, without waiting for the timer
    }

    // Purpose:       The "Apply" button of the aging time - gives the shown switch the typed number of seconds.
    // Precondition:  receives nothing (uses MacAgingInput). A switch should be shown.
    // Postcondition: returns nothing - the switch uses the new time (and the project is marked unsaved), or MacAgingError
    //                says why not.
    [RelayCommand]
    private void ApplyMacAging()
    {
        if (_device is not Switch networkSwitch)
            return;

        // Is the text a whole number? "out var seconds" = the number, when it is one
        if (!int.TryParse(MacAgingInput, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            MacAgingError = "Type the aging time as a whole number of seconds, e.g. 300.";
            return;
        }

        // The service checks the rule (above 0), saves it, and marks the project unsaved
        var result = _deviceService.SetSwitchMacAgingTime(networkSwitch, seconds);

        if (result.IsSuccess)
        {
            MacAgingError = null;
            MacAgingInput = networkSwitch.MacAgingTimeSeconds.ToString(CultureInfo.InvariantCulture);   // as saved
            RefreshMacTable();   // a shorter time may make some lines too old right away
        }
        else
        {
            MacAgingError = result.ErrorMessage;
        }
    }

    // ----- ARP (step 19) -----

    // Purpose:       Shows or hides the ARP section for the shown device.
    // Precondition:  receives nothing (uses the shown device).
    // Postcondition: returns nothing. For a device that speaks IP: the section is visible and its table is read.
    //                Otherwise (a switch, or the panel closed): hidden, and no lines. The IP box and the error start empty.
    private void ShowArpSection()
    {
        ArpError = null;                  // no old error from another device
        ArpTargetInput = string.Empty;    // nor its typed address

        // "is IArpDevice" = the shown device speaks IP (a PC, laptop, server or router) - it has an ARP table
        HasArp = _device is IArpDevice;

        if (HasArp)
        {
            RefreshArpTable();
        }
        else
        {
            ArpTableRows.Clear();
            HasArpTableRows = false;
        }
    }

    // Purpose:       Reads the shown device's ARP table again, and shows it.
    // Precondition:  receives nothing (uses the shown device). On the UI thread.
    // Postcondition: returns nothing - ArpTableRows holds one row per line that is still true (nothing is rebuilt when the
    //                rows are the same as before); HasArpTableRows says if there are any.
    private void RefreshArpTable()
    {
        // Not a device that speaks IP - nothing to read. Otherwise keep it as an IArpDevice in "arpDevice"
        if (_device is not IArpDevice arpDevice)
            return;

        var now = _simulation.SimulationTime;   // the simulation time - the ages are counted from it

        // Turn each line into text: the IP address, its MAC address, and "port · age", e.g. "Fa0 · 12s"
        var rows = _simulation.GetArpTable(arpDevice)
            .Select(e => new ArpTableRow(
                e.IpAddress.ToString(),
                e.MacAddress.ToString(),
                $"{e.Port.ShortName} · {(int)(now - e.LearnedAt).TotalSeconds}s"))
            .ToList();

        // The same rows as on the screen? (records compare by value) - then leave the list alone
        if (rows.SequenceEqual(ArpTableRows))
            return;

        ArpTableRows.Clear();
        foreach (var row in rows)
            ArpTableRows.Add(row);

        HasArpTableRows = ArpTableRows.Count > 0;
    }

    // Purpose:       The "Find MAC (ARP)" button - the shown device looks for the MAC address of the typed IP address.
    // Precondition:  receives nothing (uses ArpTargetInput). A device that speaks IP should be shown.
    // Postcondition: returns nothing. The answer was already in the ARP table, or the ARP question is on its way (the
    //                status line at the top shows what happens, and the table fills when the answer arrives); or ArpError
    //                says why not.
    // [RelayCommand] = CommunityToolkit makes "FindMacAddressCommand", which the button calls
    [RelayCommand]
    private void FindMacAddress()
    {
        // No device shown - nothing to do
        if (_device is null)
            return;

        // Is the typed text an IP address? "out var targetIp" = the address, when it is one
        if (!IPv4Address.TryParse(ArpTargetInput, out var targetIp))
        {
            ArpError = "Type an IP address as four numbers from 0 to 255 with dots, e.g. 192.168.1.20.";
            return;
        }

        // The service checks everything and sends the question (or finds it in the table)
        var result = _simulation.FindMacAddress(_device, targetIp);

        // "? :" = success -> no error; failure -> the reason
        ArpError = result.IsSuccess ? null : result.ErrorMessage;
        RefreshArpTable();   // a line may have been removed on the way (too old) - show it at once
    }

    // Purpose:       The ARP section's "Clear table" button - empties the shown device's ARP table.
    // Precondition:  receives nothing. A device that speaks IP should be shown.
    // Postcondition: returns nothing - the table is empty (the device asks again next time).
    // [RelayCommand] = CommunityToolkit makes "ClearArpTableCommand", which the button calls
    [RelayCommand]
    private void ClearArpTable()
    {
        if (_device is not IArpDevice arpDevice)
            return;

        _simulation.ClearArpTable(arpDevice);
        RefreshArpTable();   // show it empty at once, without waiting for the timer
    }

    // ----- PING (step 20) -----

    // Purpose:       Shows or hides the PING section for the shown device.
    // Precondition:  receives nothing (uses the shown device).
    // Postcondition: returns nothing. For a device that sends IP packets: the section is visible and shows the device's
    //                last ping (it is kept while the panel shows other devices). Otherwise (a switch, or the panel
    //                closed): hidden, and empty. The IP box and the error start empty.
    private void ShowPingSection()
    {
        PingError = null;                  // no old error from another device
        PingTargetInput = string.Empty;    // nor its typed address

        // "is IIpDevice" = the shown device sends IP packets (a PC, laptop, server or router) - it can ping
        HasPing = _device is IIpDevice;

        if (HasPing)
        {
            RefreshPing();
        }
        else
        {
            PingOutput = string.Empty;
            HasPingOutput = false;
            IsPinging = false;
        }
    }

    // Purpose:       Reads the shown device's last ping again, and shows it.
    // Precondition:  receives nothing (uses the shown device). On the UI thread.
    // Postcondition: returns nothing - PingOutput holds its lines, one under the other; HasPingOutput says if there are
    //                any; IsPinging says if it still runs.
    private void RefreshPing()
    {
        // Not a device that can ping - nothing to read
        if (_device is not IIpDevice)
            return;

        // The lines, one under the other. "Environment.NewLine" = the end-of-line of this operating system.
        // Setting the same text again changes nothing on the screen (an [ObservableProperty] only reports a real change)
        PingOutput = string.Join(Environment.NewLine, _simulation.GetPingLines(_device));
        HasPingOutput = PingOutput.Length > 0;
        IsPinging = _simulation.IsPinging(_device);
    }

    // Purpose:       The "Ping" button - the shown device pings the typed IP address (4 attempts).
    // Precondition:  receives nothing (uses PingTargetInput). A device that sends IP packets should be shown.
    // Postcondition: returns nothing. The ping started - its lines appear in the results box as it goes on (the timer
    //                reads them); or PingError says why not.
    // [RelayCommand] = CommunityToolkit makes "StartPingCommand", which the button calls
    [RelayCommand]
    private void StartPing()
    {
        // No device shown - nothing to do
        if (_device is null)
            return;

        // An IP address -> a ping by address. Step 24: otherwise a NAME (e.g. grades.school) -> a ping by name: the
        // device's DNS client finds the address first. "? :" = which of the two the service is asked for
        OperationResult result;
        if (IPv4Address.TryParse(PingTargetInput, out var target))
        {
            result = _simulation.StartPing(_device, target);
        }
        else if (DnsName.TryNormalize(PingTargetInput, out var name))
        {
            result = _simulation.StartPingByName(_device, name);
        }
        else
        {
            PingError = "Type an IP address (e.g. 192.168.1.20) or a name (e.g. grades.school).";
            return;
        }

        // "? :" = success -> no error; failure -> the reason
        PingError = result.IsSuccess ? null : result.ErrorMessage;
        RefreshPing();   // show "Pinging ..." at once, without waiting for the timer
    }

    // ----- VLAN SETTINGS (step 22) -----

    // Purpose:       Shows the picked switch port's VLAN settings in the boxes.
    // Precondition:  receives nothing (uses the shown device and SelectedVlanPort).
    // Postcondition: returns nothing - the mode, the VLAN box and the allowed box hold the port's settings (Access, "1",
    //                "all" when no switch port is picked); no error is shown.
    private void FillVlanInputs()
    {
        VlanError = null;

        // "is Switch sw" and "is { } port" = a switch is shown AND a port is picked - keep them in "sw" and "port"
        if (_device is Switch sw && SelectedVlanPort is { } port)
        {
            var settings = sw.GetPortVlan(port.Interface);
            VlanModeIndex = settings.Mode == SwitchPortMode.Trunk ? 1 : 0;
            AccessVlanInput = settings.AccessVlan.ToString(CultureInfo.InvariantCulture);
            TrunkAllowedInput = settings.Allowed.ToString();
        }
        else
        {
            VlanModeIndex = 0;
            AccessVlanInput = "1";
            TrunkAllowedInput = "all";
        }
    }

    // Purpose:       Called by CommunityToolkit whenever SelectedVlanPort changes ("partial" = it fills in a method the
    //                toolkit declared) - another port was picked in VLAN SETTINGS.
    // Precondition:  receives value - the new pick.
    // Postcondition: returns nothing - the boxes show its settings (not during a reload - LoadInterfaces decides then).
    partial void OnSelectedVlanPortChanged(DeviceInterfaceItem? value)
    {
        if (!_isReloading)
        {
            FillVlanInputs();
        }
    }

    // Purpose:       The VLAN SETTINGS "Apply" button - gives the picked switch port the typed settings.
    // Precondition:  receives nothing (uses the mode and the boxes). A switch and a port should be picked.
    // Postcondition: returns nothing. The port uses the new settings (its card shows them), or VlanError says why not.
    // [RelayCommand] = CommunityToolkit makes "ApplyVlanCommand", which the button calls
    [RelayCommand]
    private void ApplyVlan()
    {
        if (_device is not Switch sw || SelectedVlanPort is not { } port)
            return;

        var mode = IsTrunkMode ? SwitchPortMode.Trunk : SwitchPortMode.Access;

        // Access needs a whole number (Core checks 1-4094); a trunk does not use this box
        var vlan = VlanIds.Default;
        if (mode == SwitchPortMode.Access &&
            !int.TryParse(AccessVlanInput.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out vlan))
        {
            VlanError = $"Type the VLAN as a number from {VlanIds.Min} to {VlanIds.Max}, e.g. 10.";
            return;
        }

        var result = _deviceService.SetSwitchPortVlan(sw, port.Interface, mode, vlan, TrunkAllowedInput);

        // "? :" = success -> no error; failure -> the reason
        VlanError = result.IsSuccess ? null : result.ErrorMessage;
    }

    // ----- DNS (step 24) -----

    // Purpose:       Shows or hides the DNS section (PC, laptop, server) and the DNS SERVER section (Server).
    // Precondition:  receives nothing (uses the shown device).
    // Postcondition: returns nothing - each section is visible and filled, or hidden and empty; the boxes start fresh.
    private void ShowDnsSections()
    {
        LookupNameInput = string.Empty;
        LookupError = null;
        DnsRecordError = null;
        RecordNameInput = string.Empty;
        RecordAddressInput = string.Empty;
        RecordRememberInput = "300";

        HasDnsClient = _device is EndDevice;
        IsServerDevice = _device is Server;

        if (!HasDnsClient)
        {
            DnsCacheRows.Clear();
            HasDnsCacheRows = false;
            LookupStatusText = null;
        }

        if (!IsServerDevice)
            DnsRecordRows.Clear();

        RefreshDns();
    }

    // Purpose:       Every half second (the timer): the last lookup's result, the DNS cache, and a Server's records.
    // Precondition:  receives nothing. On the UI thread.
    // Postcondition: returns nothing - the DNS sections show what is true now (nothing is rebuilt when unchanged).
    private void RefreshDns()
    {
        if (_device is not EndDevice endDevice)
            return;

        var now = _simulation.SimulationTime;
        LookupStatusText = _simulation.GetLookupStatus(endDevice);

        // The cache: "name -> address", and "forgotten in ... s"
        var cache = _simulation.GetDnsCache(endDevice).Select(e => new DnsCacheRow(
                e.Name, e.Address.ToString(), $"forgotten in {Math.Max(0, (long)(e.ExpiresAt - now).TotalSeconds)} s"))
            .ToList();
        if (!cache.SequenceEqual(DnsCacheRows))
        {
            DnsCacheRows.Clear();
            foreach (var row in cache)
                DnsCacheRows.Add(row);
        }

        HasDnsCacheRows = DnsCacheRows.Count > 0;

        // A Server: its records
        if (endDevice is Server server)
        {
            var records = server.DnsServer.Records.Select(r => new DnsRecordRow(
                    r.Name, r.Address.ToString(), $"remembered for {(long)r.RememberFor.TotalSeconds} s"))
                .ToList();
            if (!records.SequenceEqual(DnsRecordRows))
            {
                DnsRecordRows.Clear();
                foreach (var row in records)
                    DnsRecordRows.Add(row);
            }
        }
    }

    // Purpose:       The "Find address (DNS)" button - looks the typed name up (no ping), like "nslookup".
    // Precondition:  receives nothing (uses LookupNameInput).
    // Postcondition: returns nothing - the lookup started (LookupStatusText shows how it goes), or LookupError says why not.
    // [RelayCommand] = CommunityToolkit makes "LookUpNameCommand", which the button calls
    [RelayCommand]
    private void LookUpName()
    {
        if (_device is null)
            return;

        var result = _simulation.LookUpName(_device, LookupNameInput);
        LookupError = result.IsSuccess ? null : result.ErrorMessage;
        RefreshDns();
    }

    // Purpose:       The DNS section's "Clear" button - forgets every remembered answer (like "ipconfig /flushdns").
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the cache is empty.
    // [RelayCommand] = CommunityToolkit makes "ClearDnsCacheCommand"
    [RelayCommand]
    private void ClearDnsCache()
    {
        if (_device is null)
            return;

        _simulation.ClearDnsCache(_device);
        RefreshDns();
    }

    // Purpose:       The DNS SERVER "Add record" button - adds the typed record to the shown Server.
    // Precondition:  receives nothing (uses the record boxes). A Server should be shown.
    // Postcondition: returns nothing - the record is answered from now on (the boxes are empty again), or
    //                DnsRecordError says why not.
    // [RelayCommand] = CommunityToolkit makes "AddDnsRecordCommand"
    [RelayCommand]
    private void AddDnsRecord()
    {
        if (_device is not Server server)
            return;

        if (!IPv4Address.TryParse(RecordAddressInput, out var address))
        {
            DnsRecordError = "Type the address the name belongs to, e.g. 192.168.10.50.";
            return;
        }

        if (!int.TryParse(RecordRememberInput.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            DnsRecordError = "Type \"Remember for\" in whole seconds, e.g. 300 (five minutes).";
            return;
        }

        // The service checks the rest (a valid name, one device's address, 10 s - 1 day, not twice, not too many)
        var result = _deviceService.AddDnsRecord(server, RecordNameInput, address, TimeSpan.FromSeconds(seconds));
        if (!result.IsSuccess)
        {
            DnsRecordError = result.ErrorMessage;
            return;
        }

        DnsRecordError = null;
        RecordNameInput = string.Empty;
        RecordAddressInput = string.Empty;
        RecordRememberInput = "300";
        RefreshDns();
    }

    // Purpose:       A record row's "Remove" button - removes that record from the shown Server.
    // Precondition:  receives row - the row whose button was pressed (CommandParameter).
    // Postcondition: returns nothing - the record is gone, or DnsRecordError says why not.
    // [RelayCommand] on a method WITH a parameter = "RemoveDnsRecordCommand", and the row arrives as "row"
    [RelayCommand]
    private void RemoveDnsRecord(DnsRecordRow? row)
    {
        if (row is null || _device is not Server server)
            return;

        var result = _deviceService.RemoveDnsRecord(server, row.Name);
        DnsRecordError = result.IsSuccess ? null : result.ErrorMessage;
        RefreshDns();
    }

    // ----- Web (step 25) -----

    // Purpose:       Shows or hides the WEB BROWSER section (PC, laptop, server) and fills the WEB SERVER section (Server -
    //                shown with IsServerDevice).
    // Precondition:  receives nothing (uses the shown device).
    // Postcondition: returns nothing - each section is filled, or emptied; the boxes start fresh.
    private void ShowWebSections()
    {
        BrowserError = null;
        WebPageError = null;
        PagePathInput = "/";
        PageTextInput = string.Empty;

        HasWebBrowser = _device is EndDevice;

        // The address box: the device's last address, or "http://" to start typing
        BrowserAddressInput = _device is EndDevice { Browser.Address.Length: > 0 } endDevice
            ? endDevice.Browser.Address
            : "http://";

        if (!HasWebBrowser)
        {
            BrowserOutput = string.Empty;
            HasBrowserOutput = false;
            BrowserPageText = null;
            HasBrowserPage = false;
            IsBrowsing = false;
            TcpConnectionRows.Clear();
            HasTcpConnectionRows = false;
        }

        if (_device is not Server)
            WebPageRows.Clear();

        RefreshWeb();
    }

    // Purpose:       Every half second (the timer): the browser's lines and page, the TCP connections, a Server's pages.
    // Precondition:  receives nothing. On the UI thread.
    // Postcondition: returns nothing - the WEB sections show what is true now (lists are rebuilt only when changed).
    private void RefreshWeb()
    {
        if (_device is not EndDevice endDevice)
            return;

        // The browser
        BrowserOutput = string.Join(Environment.NewLine, _simulation.GetBrowserLines(endDevice));
        HasBrowserOutput = BrowserOutput.Length > 0;
        BrowserPageText = _simulation.GetBrowserPage(endDevice);
        HasBrowserPage = BrowserPageText is not null;
        IsBrowsing = _simulation.IsBrowsing(endDevice);

        // The TCP connections: "our address:port -> its address:port", and the state
        var connections = _simulation.GetTcpConnections(endDevice)
            .Select(c => new TcpConnectionRow($"{c.LocalAddress}:{c.LocalPort} -> {c.RemoteAddress}:{c.RemotePort}", c.State.ToString()))
            .ToList();
        if (!connections.SequenceEqual(TcpConnectionRows))
        {
            TcpConnectionRows.Clear();
            foreach (var row in connections)
                TcpConnectionRows.Add(row);
        }

        HasTcpConnectionRows = TcpConnectionRows.Count > 0;

        // A Server: its pages - the path, and the first characters of the text on one line
        if (endDevice is Server server)
        {
            var pages = server.WebServer.Pages.Select(p =>
                {
                    var oneLine = p.Text.ReplaceLineEndings(" ");
                    return new WebPageRow(p.Path, oneLine.Length > 60 ? oneLine[..60] + "..." : oneLine);
                })
                .ToList();
            if (!pages.SequenceEqual(WebPageRows))
            {
                WebPageRows.Clear();
                foreach (var row in pages)
                    WebPageRows.Add(row);
            }
        }
    }

    // Purpose:       The WEB BROWSER "Go" button - the shown device opens the typed address.
    // Precondition:  receives nothing (uses BrowserAddressInput).
    // Postcondition: returns nothing - it started (the lines appear as it goes on), or BrowserError says why not.
    // [RelayCommand] = CommunityToolkit makes "OpenWebPageCommand", which the button calls
    [RelayCommand]
    private void OpenWebPage()
    {
        if (_device is null)
            return;

        var result = _simulation.OpenWebPage(_device, BrowserAddressInput);
        BrowserError = result.IsSuccess ? null : result.ErrorMessage;
        RefreshWeb();   // show "Opening ..." at once, without waiting for the timer
    }

    // Purpose:       The WEB SERVER "Add page" button - adds the typed page to the shown Server.
    // Precondition:  receives nothing (uses the page boxes). A Server should be shown.
    // Postcondition: returns nothing - browsers get the page from now on (the boxes start fresh), or WebPageError says
    //                why not.
    // [RelayCommand] = CommunityToolkit makes "AddWebPageCommand"
    [RelayCommand]
    private void AddWebPage()
    {
        if (_device is not Server server)
            return;

        // The service checks everything (a valid path, a text of 1 to 2,000 characters, not twice, not too many)
        var result = _deviceService.AddWebPage(server, PagePathInput, PageTextInput);
        if (!result.IsSuccess)
        {
            WebPageError = result.ErrorMessage;
            return;
        }

        WebPageError = null;
        PagePathInput = "/";
        PageTextInput = string.Empty;
        RefreshWeb();
    }

    // Purpose:       A page row's "Remove" button - removes that page from the shown Server.
    // Precondition:  receives row - the row whose button was pressed (CommandParameter).
    // Postcondition: returns nothing - the page is gone, or WebPageError says why not.
    // [RelayCommand] on a method WITH a parameter = "RemoveWebPageCommand", and the row arrives as "row"
    [RelayCommand]
    private void RemoveWebPage(WebPageRow? row)
    {
        if (row is null || _device is not Server server)
            return;

        var result = _deviceService.RemoveWebPage(server, row.Path);
        WebPageError = result.IsSuccess ? null : result.ErrorMessage;
        RefreshWeb();
    }

    // Purpose:       A page row's "Edit" button - puts the page's path and text in the "Add page" boxes, so it can be
    //                changed (remove the old one, then add it again).
    // Precondition:  receives row.
    // Postcondition: returns nothing - the boxes hold the page.
    // [RelayCommand] on a method WITH a parameter = "CopyWebPageCommand"
    [RelayCommand]
    private void CopyWebPage(WebPageRow? row)
    {
        if (row is null || _device is not Server server)
            return;

        var page = server.WebServer.Pages.FirstOrDefault(p => p.Path == row.Path);
        if (page is null)
            return;

        PagePathInput = page.Path;
        PageTextInput = page.Text;
        WebPageError = null;
    }

    // ----- DHCP (step 23) -----

    // Purpose:       Called by CommunityToolkit whenever IpModeIndex changes - the user picked Static or DHCP for the
    //                port picked in IP SETTINGS.
    // Precondition:  receives value - 0 Static, 1 DHCP.
    // Postcondition: returns nothing. The port uses the new mode (DHCP -> it asks for an address right away), or
    //                AddressError says why not. Nothing happens while the panel itself fills the mode in.
    partial void OnIpModeIndexChanged(int value)
    {
        if (_isLoadingIpMode || _device is null || SelectedPort is not { } port)
            return;

        var result = _simulation.SetPortDhcp(_device, port.Interface, useDhcp: value == 1);
        AddressError = result.IsSuccess ? null : result.ErrorMessage;

        LoadInterfaces();   // the address was taken off - the cards show it
        FillIPv4Inputs();   // the boxes too (empty now), and the DHCP status
    }

    // Purpose:       The "Renew" button - the picked DHCP port asks for an address again now (like "ipconfig /renew").
    // Precondition:  receives nothing. A DHCP port should be picked.
    // Postcondition: returns nothing - a Discover went out, or AddressError says why not.
    // [RelayCommand] = CommunityToolkit makes "RenewDhcpCommand", which the button calls
    [RelayCommand]
    private void RenewDhcp()
    {
        if (_device is null || SelectedPort is not { } port)
            return;

        var result = _simulation.RenewDhcp(_device, port.Interface);
        AddressError = result.IsSuccess ? null : result.ErrorMessage;
        RefreshDhcpClient();
    }

    // Purpose:       Every half second (the timer): shows where the picked DHCP port is, and - when a DHCP client
    //                changed an address on this device - rebuilds the cards and the boxes.
    // Precondition:  receives nothing. On the UI thread.
    // Postcondition: returns nothing - DhcpStatusText, the cards and (for a DHCP port) the boxes are up to date.
    private void RefreshDhcpClient()
    {
        if (_device is not EndDevice)
            return;

        // The addresses of all the ports as one text: a change means a DHCP client set or took off an address
        var signature = string.Join("|", _device.Interfaces.Select(p => $"{p.IPv4Configuration}/{p.IPv4DefaultGateway}"));
        if (signature != _lastAddressesSignature)
        {
            _lastAddressesSignature = signature;
            LoadInterfaces();

            // The boxes show the new address only for a DHCP port - a Static port keeps what the user is typing
            if (IsDhcpMode)
                FillIPv4Inputs();
        }

        DhcpStatusText = SelectedPort is { } port ? _simulation.GetDhcpStatus(_device, port.Interface) : null;
    }

    // Purpose:       Reads the shown router's DHCP pools and leases again, and shows them.
    // Precondition:  receives nothing. On the UI thread.
    // Postcondition: returns nothing - DhcpPoolRows and DhcpBindingRows hold one row each (nothing is rebuilt when the
    //                rows are the same as before); HasDhcpBindings says if any address was handed out.
    private void RefreshDhcpServer()
    {
        if (_device is not Router router)
            return;

        var now = _simulation.SimulationTime;

        // The pools: "gateway ... · not handed out: ... · lease ... min"
        var pools = router.DhcpServer.Pools.Select(p => new DhcpPoolRow(
                p.Name,
                $"{p.Network}/{p.Mask.PrefixLength}",
                $"gateway {(p.Gateway?.ToString() ?? "none")}" +
                (p.Dns is { } dns ? $" · DNS {dns}" : "") +
                (p.ExcludedFrom is { } from && p.ExcludedTo is { } to ? $" · not handed out: {from} - {to}" : "") +
                $" · lease {(long)p.LeaseTime.TotalMinutes} min"))
            .ToList();
        if (!pools.SequenceEqual(DhcpPoolRows))
        {
            DhcpPoolRows.Clear();
            foreach (var row in pools)
                DhcpPoolRows.Add(row);
        }

        // The leases: "pool ... · ends in ... s"
        var bindings = _simulation.GetDhcpBindings(router).Select(b => new DhcpBindingRow(
                b.Address.ToString(),
                b.ClientMac.ToString(),
                $"pool {b.PoolName} · ends in {Math.Max(0, (long)(b.ExpiresAt - now).TotalSeconds)} s"))
            .ToList();
        if (!bindings.SequenceEqual(DhcpBindingRows))
        {
            DhcpBindingRows.Clear();
            foreach (var row in bindings)
                DhcpBindingRows.Add(row);
        }

        HasDhcpBindings = DhcpBindingRows.Count > 0;
    }

    // Purpose:       The DHCP SERVER "Add pool" button - adds the typed pool to the shown router.
    // Precondition:  receives nothing (uses the pool boxes). A router should be shown.
    // Postcondition: returns nothing. The pool is used (the boxes are empty again), or DhcpPoolError says why not.
    // [RelayCommand] = CommunityToolkit makes "AddDhcpPoolCommand", which the button calls
    [RelayCommand]
    private void AddDhcpPool()
    {
        if (_device is not Router router)
            return;

        // The required boxes, one by one - so the message says which one is wrong
        if (!IPv4Address.TryParse(PoolNetworkInput, out var network))
        {
            DhcpPoolError = "Type the pool's network, e.g. 192.168.10.0.";
            return;
        }

        if (!TryParseMask(PoolMaskInput, out var mask))
        {
            DhcpPoolError = "Type the mask like 255.255.255.0, or its length like /24.";
            return;
        }

        if (!int.TryParse(PoolLeaseMinutesInput.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
        {
            DhcpPoolError = "Type the lease time in whole minutes, e.g. 1440 (one day) or 2 (to watch renewals).";
            return;
        }

        // The optional boxes: empty = none; otherwise they must be addresses
        if (!TryParseOptionalAddress(PoolGatewayInput, out var gateway) ||
            !TryParseOptionalAddress(PoolDnsInput, out var dns) ||
            !TryParseOptionalAddress(PoolExcludedFromInput, out var excludedFrom) ||
            !TryParseOptionalAddress(PoolExcludedToInput, out var excludedTo))
        {
            DhcpPoolError = "The gateway, DNS and excluded boxes take an IP address, e.g. 192.168.10.1 - or stay empty.";
            return;
        }

        // The service checks the rest (name, network, range, lease - and no second pool for the same network)
        var result = _deviceService.AddDhcpPool(router, PoolNameInput, network, mask, gateway, dns, excludedFrom, excludedTo,
            TimeSpan.FromMinutes(minutes));
        if (!result.IsSuccess)
        {
            DhcpPoolError = result.ErrorMessage;
            return;
        }

        ClearDhcpPoolInputs();
        RefreshDhcpServer();   // show it at once
    }

    // Purpose:       A pool row's "Remove" button - removes that pool from the shown router.
    // Precondition:  receives row - the row whose button was pressed (CommandParameter).
    // Postcondition: returns nothing - the pool is gone, or DhcpPoolError says why not.
    // [RelayCommand] on a method WITH a parameter = "RemoveDhcpPoolCommand", and the button's row arrives as "row"
    [RelayCommand]
    private void RemoveDhcpPool(DhcpPoolRow? row)
    {
        if (row is null || _device is not Router router)
            return;

        var result = _deviceService.RemoveDhcpPool(router, row.Name);
        DhcpPoolError = result.IsSuccess ? null : result.ErrorMessage;
        RefreshDhcpServer();
    }

    // Purpose:       Empties the "Add pool" boxes (mask back to /24, lease back to one day) and the error.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing.
    private void ClearDhcpPoolInputs()
    {
        DhcpPoolError = null;
        PoolNameInput = string.Empty;
        PoolNetworkInput = string.Empty;
        PoolMaskInput = "255.255.255.0";
        PoolGatewayInput = string.Empty;
        PoolDnsInput = string.Empty;
        PoolExcludedFromInput = string.Empty;
        PoolExcludedToInput = string.Empty;
        PoolLeaseMinutesInput = "1440";
    }

    // Purpose:       Reads a box that may stay empty: empty -> no address; otherwise it must be an address.
    // Precondition:  receives text - what was typed.
    // Postcondition: returns true and the address (or null for empty) in "address"; false when it is not an address.
    private static bool TryParseOptionalAddress(string? text, out IPv4Address? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;

        if (!IPv4Address.TryParse(text.Trim(), out var parsed))
            return false;

        address = parsed;
        return true;
    }

    // ----- SUBINTERFACES (step 22.2) -----

    // Purpose:       The SUBINTERFACES "Add" button - adds a subinterface for the typed VLAN on the picked physical port.
    // Precondition:  receives nothing (uses SelectedSubinterfaceParent and SubinterfaceVlanInput). A router should be shown.
    // Postcondition: returns nothing. The subinterface exists (it appears in PORTS and in IP SETTINGS - the service
    //                raised InterfacesChanged) and the VLAN box is empty again; or SubinterfaceError says why not.
    // [RelayCommand] = CommunityToolkit makes "AddSubinterfaceCommand", which the button calls
    [RelayCommand]
    private void AddSubinterface()
    {
        if (_device is not Router router || SelectedSubinterfaceParent is not { } parent)
            return;

        // A whole number (Core checks 1-4094)
        if (!int.TryParse(SubinterfaceVlanInput.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var vlan))
        {
            SubinterfaceError = $"Type the VLAN as a number from {VlanIds.Min} to {VlanIds.Max}, e.g. 10.";
            return;
        }

        var result = _deviceService.AddRouterSubinterface(router, parent.Interface, vlan);
        if (!result.IsSuccess)
        {
            SubinterfaceError = result.ErrorMessage;
            return;
        }

        SubinterfaceError = null;
        SubinterfaceVlanInput = string.Empty;   // ready for the next one
    }

    // Purpose:       A subinterface card's "Remove" button - removes that subinterface.
    // Precondition:  receives port - the card whose button was pressed (CommandParameter).
    // Postcondition: returns nothing - it is gone (InterfacesChanged), or SubinterfaceError says why not.
    // [RelayCommand] on a method WITH a parameter = "RemoveSubinterfaceCommand", and the card arrives as "port"
    [RelayCommand]
    private void RemoveSubinterface(DeviceInterfaceItem? port)
    {
        if (port is null || _device is not Router router)
            return;

        var result = _deviceService.RemoveRouterSubinterface(router, port.Interface);
        SubinterfaceError = result.IsSuccess ? null : result.ErrorMessage;
    }

    // ----- ROUTING TABLE (step 21) -----

    // Purpose:       Shows or hides the ROUTING TABLE section for the shown device.
    // Precondition:  receives nothing (uses the shown device).
    // Postcondition: returns nothing. For a router: the section is visible, the IP routing box shows its state and the
    //                table is read. Otherwise (another device, or the panel closed): hidden, and no lines. The three
    //                boxes and the error start fresh.
    private void ShowRoutingSection()
    {
        RouteError = null;                    // no old error from another device
        RouteNetworkInput = string.Empty;     // nor its typed route
        RouteMaskInput = "255.255.255.0";
        RouteNextHopInput = string.Empty;
        SubinterfaceError = null;             // step 22.2: nor its subinterface error / typed VLAN
        SubinterfaceVlanInput = string.Empty;
        ClearDhcpPoolInputs();                // step 23: nor its typed pool
        RipError = null;                      // step 25.2: nor its RIP error
        OspfError = null;                     // step 25.7: nor its OSPF error / typed values
        OspfRouterIdInput = string.Empty;
        OspfCostInput = string.Empty;

        // "is Router router" = the shown device IS a router - keep it as one in "router"
        if (_device is Router router)
        {
            IsRouter = true;

            // Fill the box from the router - NOT a user change, so the service is not called (see OnIpRoutingEnabledChanged)
            _isLoadingRouting = true;
            IpRoutingEnabled = router.IpRoutingEnabled;
            RipLoopProtection = router.Rip.LoopProtection;   // step 25.3
            RipFastTimers = router.Rip.FastTimers;           // step 25.4
            _isLoadingRouting = false;

            RefreshRoutingTable();
            RefreshRip();          // step 25.2: its RIP networks
            RefreshOspf();         // step 25.7: its OSPF section
            RefreshDhcpServer();   // step 23: its pools and leases
        }
        else
        {
            IsRouter = false;
            RouteRows.Clear();
            ProtocolNetworkRows.Clear();    // step 25.2
            HasRipNetworks = false;
            RipNeighborLines.Clear();  // step 25.4
            HasRipNeighbors = false;
            OspfNetworkRows.Clear();   // step 25.7
            OspfCostLines.Clear();
            OspfPortNames.Clear();
            OspfNeighborLines.Clear();
            OspfDatabaseLines.Clear();
            HasOspfNeighbors = false;
            HasOspfDatabase = false;
            DhcpPoolRows.Clear();      // step 23
            DhcpBindingRows.Clear();
            HasDhcpBindings = false;
        }
    }

    // Purpose:       Reads the shown router's routing table again, and shows it.
    // Precondition:  receives nothing (uses the shown device). On the UI thread.
    // Postcondition: returns nothing - RouteRows holds one row per line (nothing is rebuilt when the rows are the same).
    private void RefreshRoutingTable()
    {
        if (_device is not Router router)
            return;

        // Turn each line into text (RouteDetails says the rest of the line)
        var rows = _deviceService.GetRoutingTable(router)
            .Select(e => new RouteRow(
                e.Kind.Letter(),
                $"{e.Network}/{e.Mask.PrefixLength}",
                RouteDetails(e),
                e.IsActive && !e.IsOverruled,   // step 25.2: a line that a more trusted one overrules is greyed out too
                e.Static))
            .ToList();

        // The same rows as on the screen? (records compare by value) - then leave the list alone (no flicker)
        if (rows.SequenceEqual(RouteRows))
            return;

        RouteRows.Clear();
        foreach (var row in rows)
            RouteRows.Add(row);
    }

    // Purpose:       Writes the second text of a routing table row: where the line leads.
    // Precondition:  receives entry - the line.
    // Postcondition: returns e.g. "directly connected, G0/0", "via 10.0.0.2 (G0/1)", "via 10.0.0.2 (G0/1) - distance 2"
    //                (a learned line), and why a line that is not used now waits.
    private string RouteDetails(RouteEntry entry)
    {
        if (entry.Kind == RouteKind.Connected)
            return $"directly connected, {entry.Port!.ShortName}";

        // Step 25.3: a RIP line that became unreachable waits to be removed
        if (entry.Kind == RouteKind.Rip && entry.Metric >= RipMessage.Unreachable)
            return $"via {entry.NextHop} - unreachable now (distance 16), removed soon";

        if (!entry.IsActive)
            return $"via {entry.NextHop} - not reachable now (no working port in its network)";

        var text = $"via {entry.NextHop} ({entry.Port!.ShortName})";

        // Step 25.2: a learned line also says how many routers are on the way; step 25.4: and how long ago it was heard of
        // (step 25.7: an OSPF line says its cost - OSPF measures speed, not routers)
        if (entry.Kind == RouteKind.Rip)
            text += $" - distance {entry.Metric}";
        else if (entry.Kind == RouteKind.Ospf)
            text += $" - cost {entry.Metric}";

        if (entry.LastHeard is { } heard)
            text += $", heard {SecondsAgo(heard)} s ago";

        return entry.IsOverruled ? $"{text} - not used: a C or S line knows this network" : text;
    }

    // ----- RIP (step 25.2) -----

    // Purpose:       Reads the shown router's networks again, and whether RIP is on for each one.
    // Precondition:  receives nothing (uses the shown device). On the UI thread.
    // Postcondition: returns nothing - ProtocolNetworkRows holds one row per network (nothing is rebuilt when the rows are the
    //                same).
    private void RefreshRip()
    {
        if (_device is not Router router)
            return;

        var rows = _deviceService.GetRipNetworks(router)
            .Select(n => new ProtocolNetworkRow(n.Prefix, n.IsEnabled))
            .ToList();

        HasRipNetworks = rows.Count > 0;
        RefreshRipNeighbors(router);   // step 25.4

        // The same rows as on the screen? (records compare by value) - then leave the list alone (no flicker)
        if (rows.SequenceEqual(ProtocolNetworkRows))
            return;

        ProtocolNetworkRows.Clear();
        foreach (var row in rows)
            ProtocolNetworkRows.Add(row);
    }

    // Purpose:       Step 25.4 - reads the shown router's RIP neighbors again.
    // Precondition:  receives router - the shown router. On the UI thread.
    // Postcondition: returns nothing - RipNeighborLines holds one line per neighbor, e.g. "10.0.12.2 on G0/1 - heard 3 s
    //                ago" (nothing is rebuilt when the lines are the same).
    private void RefreshRipNeighbors(Router router)
    {
        var lines = _deviceService.GetRipNeighbors(router)
            .Select(n => $"{n.Address} on {n.Port.ShortName} - heard {SecondsAgo(n.LastHeard)} s ago")
            .ToList();

        HasRipNeighbors = lines.Count > 0;

        if (lines.SequenceEqual(RipNeighborLines))
            return;

        RipNeighborLines.Clear();
        foreach (var line in lines)
            RipNeighborLines.Add(line);
    }

    // Purpose:       Step 25.4 - how many whole seconds ago something happened, in simulation time.
    // Precondition:  receives time - when it happened.
    // Postcondition: returns the seconds (0 or more).
    private int SecondsAgo(TimeSpan time) =>
        Math.Max(0, (int)(_simulation.SimulationTime - time).TotalSeconds);   // "(int)" = drop the part after the point

    // ----- OSPF (step 25.7) -----

    // Purpose:       Reads the shown router's OSPF section again: networks, Router ID, costs, neighbors and map.
    // Precondition:  receives nothing (uses the shown device). On the UI thread.
    // Postcondition: returns nothing - every list holds the router's current state (a list is not rebuilt when it did not
    //                change, so nothing flickers and a picked port stays picked).
    private void RefreshOspf()
    {
        if (_device is not Router router)
            return;

        var ospf = router.Ospf;

        Replace(OspfNetworkRows, _deviceService.GetOspfNetworks(router).Select(n => new ProtocolNetworkRow(n.Prefix, n.IsEnabled)).ToList());

        // "?.ToString() ?? ..." = the address as text, or a sentence when there is none
        OspfRouterIdText = ospf.ManualRouterId is { } typed
            ? $"Router ID: {typed} (typed)"
            : $"Router ID: {ospf.RouterId?.ToString() ?? "none yet - give a port an IP address"} (automatic - the highest address)";

        // The ports that can carry IP (an address, Ethernet) - their costs
        var ports = router.Interfaces.Where(p => p.IPv4Configuration is not null && p.MacAddress is not null).ToList();
        Replace(OspfCostLines, ports.Select(p => $"{p.ShortName}: cost {ospf.CostOf(p)}{(ospf.HasManualCost(p) ? " (typed)" : " (default)")}").ToList());
        Replace(OspfPortNames, ports.Select(p => p.Name).ToList());

        var neighbors = _deviceService.GetOspfNeighbors(router)
            .Select(n => $"{n.RouterId} at {n.Address} on {n.Port.ShortName} - {n.State} - Hello {SecondsAgo(n.LastHeard)} s ago")
            .ToList();
        HasOspfNeighbors = neighbors.Count > 0;
        Replace(OspfNeighborLines, neighbors);

        var map = _deviceService.GetOspfDatabase(router).Select(l => l.Describe()).ToList();
        HasOspfDatabase = map.Count > 0;
        Replace(OspfDatabaseLines, map);
    }

    // Purpose:       Step 25.7 - puts new items into a list on the screen, only when they differ from what is there.
    // Precondition:  receives list - the list on the screen; items - the new items. "<T>" = works for any kind of item.
    // Postcondition: returns nothing - the list holds exactly the items.
    private static void Replace<T>(ObservableCollection<T> list, List<T> items)
    {
        if (items.SequenceEqual(list))
            return;

        list.Clear();
        foreach (var item in items)
            list.Add(item);
    }

    // Purpose:       Step 25.7 - a click on a network's OSPF box - turns OSPF on or off for it.
    // Precondition:  receives row - the row whose box was clicked, with the state BEFORE the click.
    // Postcondition: returns nothing. OSPF changed, or OspfError says why not; the boxes show the real state.
    [RelayCommand]
    private void ToggleOspfNetwork(ProtocolNetworkRow? row)
    {
        if (row is null || _device is not Router router)
            return;

        var result = _deviceService.SetRouterOspfNetwork(router, row.Prefix, !row.IsEnabled);
        OspfError = result.IsSuccess ? null : result.ErrorMessage;

        OspfNetworkRows.Clear();   // drawn again from the router's real state (also after a refusal)
        RefreshOspf();
        RefreshRoutingTable();
    }

    // Purpose:       Step 25.7 - the Router ID's Apply button: the typed Router ID, or automatic when the box is empty.
    // Precondition:  receives nothing (uses OspfRouterIdInput).
    // Postcondition: returns nothing - the router uses it (the box empties), or OspfError says why not.
    [RelayCommand]
    private void ApplyOspfRouterId()
    {
        if (_device is not Router router)
            return;

        IPv4Address? routerId = null;   // empty = automatic
        if (!string.IsNullOrWhiteSpace(OspfRouterIdInput))
        {
            if (!IPv4Address.TryParse(OspfRouterIdInput.Trim(), out var typed))
            {
                OspfError = "Type the Router ID like an address, e.g. 1.1.1.1 (or leave it empty for automatic).";
                return;
            }
            routerId = typed;
        }

        var result = _deviceService.SetRouterOspfRouterId(router, routerId);
        OspfError = result.IsSuccess ? null : result.ErrorMessage;
        if (result.IsSuccess)
            OspfRouterIdInput = string.Empty;
        RefreshOspf();
    }

    // Purpose:       Step 25.7 - the cost's Apply button: the typed cost for the picked port, or its default when the
    //                box is empty.
    // Precondition:  receives nothing (uses OspfSelectedPortName and OspfCostInput).
    // Postcondition: returns nothing - the port has the cost (the box empties), or OspfError says why not.
    [RelayCommand]
    private void ApplyOspfCost()
    {
        if (_device is not Router router)
            return;

        var port = router.Interfaces.FirstOrDefault(p => p.Name == OspfSelectedPortName);
        if (port is null)
        {
            OspfError = "Pick a port first.";
            return;
        }

        int? cost = null;   // empty = the default
        if (!string.IsNullOrWhiteSpace(OspfCostInput))
        {
            if (!int.TryParse(OspfCostInput.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var typed))
            {
                OspfError = $"Type the cost as a whole number from {OspfProcess.MinCost} to {OspfProcess.MaxCost} (or leave it empty for the default).";
                return;
            }
            cost = typed;
        }

        var result = _deviceService.SetRouterOspfCost(router, port, cost);
        OspfError = result.IsSuccess ? null : result.ErrorMessage;
        if (result.IsSuccess)
            OspfCostInput = string.Empty;
        RefreshOspf();
    }

    // Purpose:       Step 25.4 - the "Send update now" button.
    // Precondition:  receives nothing. A router should be shown.
    // Postcondition: returns nothing - the update goes out at the next tick, or RipError says why not.
    // [RelayCommand] = CommunityToolkit makes "SendRipUpdateNowCommand", which the button calls
    [RelayCommand]
    private void SendRipUpdateNow()
    {
        if (_device is not Router router)
            return;

        var result = _deviceService.SendRipUpdateNow(router);
        RipError = result.IsSuccess ? null : result.ErrorMessage;
    }

    // Purpose:       A click on a network's RIP box - turns RIP on or off for it.
    // Precondition:  receives row - the row whose box was clicked (CommandParameter), with the state BEFORE the click.
    // Postcondition: returns nothing. RIP changed (the project is marked "unsaved"), or RipError says why not; the boxes
    //                show the real state.
    // [RelayCommand] = CommunityToolkit makes "ToggleRipNetworkCommand", which the box calls
    [RelayCommand]
    private void ToggleRipNetwork(ProtocolNetworkRow? row)
    {
        if (row is null || _device is not Router router)
            return;

        var result = _deviceService.SetRouterRipNetwork(router, row.Prefix, !row.IsEnabled);
        RipError = result.IsSuccess ? null : result.ErrorMessage;

        // Empty the list first, so the boxes are always drawn again from the router's real state (also after a refusal)
        ProtocolNetworkRows.Clear();
        RefreshRip();
        RefreshRoutingTable();   // turning RIP off removes learned lines at once
    }

    // Purpose:       The "Add route" button - adds the typed static route to the shown router.
    // Precondition:  receives nothing (uses the three boxes). A router should be shown.
    // Postcondition: returns nothing. The route is in the table (the boxes empty again, the mask back to /24), or
    //                RouteError says why not.
    // [RelayCommand] = CommunityToolkit makes "AddStaticRouteCommand", which the button calls
    [RelayCommand]
    private void AddStaticRoute()
    {
        if (_device is not Router router)
            return;

        // The three boxes must hold addresses / a mask - checked one by one, so the message says which one is wrong
        if (!IPv4Address.TryParse(RouteNetworkInput, out var network))
        {
            RouteError = "Type the destination network as an address, e.g. 172.16.0.0 (or 0.0.0.0 for the default route).";
            return;
        }

        if (!TryParseMask(RouteMaskInput, out var mask))
        {
            RouteError = "Type the mask like 255.255.255.0, or its length like /24 (0.0.0.0 or /0 for the default route).";
            return;
        }

        if (!IPv4Address.TryParse(RouteNextHopInput, out var nextHop))
        {
            RouteError = "Type the next hop as the IP address of the next router, e.g. 10.0.0.2.";
            return;
        }

        // The service checks the rest (a network address, not our own address, not twice, not too many)
        var result = _deviceService.AddStaticRoute(router, network, mask, nextHop);
        if (!result.IsSuccess)
        {
            RouteError = result.ErrorMessage;
            return;
        }

        // Done - empty boxes for the next route
        RouteError = null;
        RouteNetworkInput = string.Empty;
        RouteMaskInput = "255.255.255.0";
        RouteNextHopInput = string.Empty;
        RefreshRoutingTable();   // show it at once
    }

    // Purpose:       A row's "Remove" button - removes that static route from the shown router.
    // Precondition:  receives row - the row whose button was pressed (CommandParameter).
    // Postcondition: returns nothing - the route is gone, or RouteError says why not.
    // [RelayCommand] on a method WITH a parameter = "RemoveStaticRouteCommand", and the button's row arrives as "row"
    [RelayCommand]
    private void RemoveStaticRoute(RouteRow? row)
    {
        // Nothing sent, not a static row, or not a router shown - nothing to remove
        if (row?.Route is not { } route || _device is not Router router)
            return;

        var result = _deviceService.RemoveStaticRoute(router, route);
        RouteError = result.IsSuccess ? null : result.ErrorMessage;
        RefreshRoutingTable();
    }

    // Purpose:       Called by CommunityToolkit whenever IpRoutingEnabled changes ("partial" = it fills in a method the
    //                toolkit declared) - the user ticked or cleared the IP routing box.
    // Precondition:  receives value - the new state.
    // Postcondition: returns nothing. The router uses the new state (the project is marked "unsaved"), or RouteError says
    //                why not. Nothing happens while the panel itself fills the box in.
    partial void OnIpRoutingEnabledChanged(bool value)
    {
        if (_isLoadingRouting || _device is not Router router)
            return;

        var result = _deviceService.SetRouterIpRouting(router, value);
        RouteError = result.IsSuccess ? null : result.ErrorMessage;
    }

    // Purpose:       Step 25.3 - called by CommunityToolkit whenever RipLoopProtection changes - the user ticked or
    //                cleared the loop protection box.
    // Precondition:  receives value - the new state.
    // Postcondition: returns nothing. The router uses the new state (the project is marked "unsaved"), or RipError says
    //                why not. Nothing happens while the panel itself fills the box in.
    partial void OnRipLoopProtectionChanged(bool value)
    {
        if (_isLoadingRouting || _device is not Router router)
            return;

        var result = _deviceService.SetRouterRipLoopProtection(router, value);
        RipError = result.IsSuccess ? null : result.ErrorMessage;
    }

    // Purpose:       Step 25.4 - called by CommunityToolkit whenever RipFastTimers changes - the user ticked or cleared
    //                the demo mode box.
    // Precondition:  receives value - the new state.
    // Postcondition: returns nothing. The router uses the new state (the project is marked "unsaved"), or RipError says
    //                why not. Nothing happens while the panel itself fills the box in.
    partial void OnRipFastTimersChanged(bool value)
    {
        if (_isLoadingRouting || _device is not Router router)
            return;

        var result = _deviceService.SetRouterRipFastTimers(router, value);
        RipError = result.IsSuccess ? null : result.ErrorMessage;
    }

    // Purpose:       Reads a mask typed either way: "255.255.255.0", or its length "/24" or "24".
    // Precondition:  receives text - what was typed.
    // Postcondition: returns true and the mask in "mask" when it is a valid mask; false otherwise.
    private static bool TryParseMask(string? text, out SubnetMask mask)
    {
        var trimmed = (text ?? string.Empty).Trim();

        // The dotted form
        if (SubnetMask.TryParse(trimmed, out mask))
            return true;

        // The length form: an optional "/" and a whole number from 0 to 32. "TrimStart('/')" = drop a "/" at the start
        if (int.TryParse(trimmed.TrimStart('/'), NumberStyles.None, CultureInfo.InvariantCulture, out var length) &&
            length is >= 0 and <= 32)
        {
            mask = SubnetMask.FromPrefixLength(length);
            return true;
        }

        return false;
    }

    // Purpose:       Builds the port lines of the shown device again, keeping the port picked in IP SETTINGS.
    // Precondition:  receives nothing (uses the shown device and the picked port).
    // Postcondition: returns nothing - Interfaces holds one fresh line per port and IPv4Ports the ones that can have an
    //                address (both empty when no device is shown); SelectedPort is the same port as before if it is still
    //                there, otherwise the first one. The three boxes are filled again ONLY when the picked port changed.
    private void LoadInterfaces()
    {
        // Remember WHICH port was picked - the real port, not its line (the lines are about to be replaced by new ones).
        // "?." = no line picked -> null
        var previousPort = SelectedPort?.Interface;
        var previousVlanPort = SelectedVlanPort?.Interface;   // step 22: the same for VLAN SETTINGS
        var previousParent = SelectedSubinterfaceParent?.Interface;   // step 22.2: the same for SUBINTERFACES

        _isReloading = true;   // from here, changes of SelectedPort are only the reload - OnSelectedPortChanged ignores them

        Interfaces.Clear();    // throw away the old lines
        IPv4Ports.Clear();     // of both lists
        VlanPorts.Clear();     // step 22: and of the VLAN SETTINGS list
        SubinterfaceParents.Clear();   // step 22.2: and of the SUBINTERFACES list

        // "is not null" = a device IS shown - build its lines (when it is null, the lists simply stay empty)
        if (_device is not null)
        {
            // One new line per port, in the device's own order (DeviceInterfaceItem turns the port into text - parts 9.1, 10.7)
            foreach (var networkInterface in _device.Interfaces)
            {
                // the port's line - step 22: a switch port also gets its VLAN in words ("is Switch sw" = the device IS a switch)
                var item = new DeviceInterfaceItem(networkInterface,
                    _device is Switch sw ? sw.GetPortVlan(networkInterface).Describe() : null);
                Interfaces.Add(item);                                   // every port goes into the PORTS list

                // Every port except the Console port goes into the IP SETTINGS list too
                if (networkInterface.InterfaceType != InterfaceType.Console)
                {
                    IPv4Ports.Add(item);

                    // Step 22.2: on a router, a physical Ethernet port can get subinterfaces
                    if (_device is Router && !networkInterface.IsSubinterface && networkInterface.SupportsEthernet)
                        SubinterfaceParents.Add(item);

                    // Step 22: on a switch, the same ports can get VLAN settings
                    if (_device is Switch)
                        VlanPorts.Add(item);
                }
            }
        }

        // Pick the same port again. FirstOrDefault(test) = the first line whose port is the remembered one, or null if
        // none is (another device, or it is gone); "?? IPv4Ports.FirstOrDefault()" = then the first line (or null if empty)
        SelectedPort = IPv4Ports.FirstOrDefault(p => p.Interface == previousPort) ?? IPv4Ports.FirstOrDefault();
        SelectedVlanPort = VlanPorts.FirstOrDefault(p => p.Interface == previousVlanPort) ?? VlanPorts.FirstOrDefault();   // step 22
        SelectedSubinterfaceParent = SubinterfaceParents.FirstOrDefault(p => p.Interface == previousParent)
            ?? SubinterfaceParents.FirstOrDefault();   // step 22.2

        _isReloading = false;   // the reload is over

        // Step 12: sum up the ports again - this runs on every reload (open, cable added / removed, port on / off...)
        PortSummaryText = BuildPortSummary();

        // A DIFFERENT port is picked now (another device was opened, or the panel was closed) - show its values.
        // The SAME port -> leave the boxes alone, so what the user typed is not lost
        if (SelectedPort?.Interface != previousPort)
        {
            FillIPv4Inputs();
        }

        // Step 22: the same for VLAN SETTINGS - a different port shows its own settings; the same port keeps what was typed
        if (SelectedVlanPort?.Interface != previousVlanPort)
        {
            FillVlanInputs();
        }
    }

    // Purpose:       Step 12 - builds the one-line summary of the shown device's ports.
    // Precondition:  receives nothing (uses the shown device).
    // Postcondition: returns e.g. "8 ports · 2 up · 5 down · 1 off · 6 free", or "" when no device is shown.
    //                up = working; off = turned off by the user; down = on but not working (no cable / wrong cable);
    //                free = no cable plugged in. up + down + off = all the ports.
    private string BuildPortSummary()
    {
        // No device shown - nothing to sum up
        if (_device is null)
        {
            return string.Empty;
        }

        // the device's real ports (not the lines - the lines are only text). Step 22.2: without the subinterfaces - they are
        // virtual, and are counted with their physical port
        var ports = _device.Interfaces.Where(p => !p.IsSubinterface).ToList();

        var total = ports.Count;                           // how many ports it has
        var up = ports.Count(p => p.IsOperational);        // Count(test) = how many pass the test: working ones
        var off = ports.Count(p => !p.IsEnabled);          // turned off by the user
        var down = total - up - off;                       // the rest: on, but not working (a working port is always on)
        var free = ports.Count(p => !p.IsConnected);       // no cable in them

        // "port" for one, "ports" for more. "a == 1 ? b : c" = if a is 1 then b, otherwise c
        var portWord = total == 1 ? "port" : "ports";

        // Put it all in one line. "$" puts the values inside {...} into the text; "·" separates the parts
        return $"{total} {portWord} · {up} up · {down} down · {off} off · {free} free";
    }
    
    // Purpose:       Fills the three IP boxes with the picked port's current values, and clears the IP error.
    // Precondition:  receives nothing (uses SelectedPort).
    // Postcondition: returns nothing - the boxes hold the port's address, mask and gateway as text ("" for each one it
    //                doesn't have, or when no port is picked), and AddressError is null.
    private void FillIPv4Inputs()
    {
        var networkInterface = SelectedPort?.Interface;   // the picked port, or null

        // "?." all along = if anything on the way is null (no port, no address, no gateway) the result is null;
        // "?? string.Empty" = then an empty box. ToString = the dotted text (parts 10.1, 10.2)
        AddressInput = networkInterface?.IPv4Configuration?.Address.ToString() ?? string.Empty;
        SubnetMaskInput = networkInterface?.IPv4Configuration?.SubnetMask.ToString() ?? string.Empty;
        DefaultGatewayInput = networkInterface?.IPv4DefaultGateway?.ToString() ?? string.Empty;
        // Step 24: the port's DNS server (typed, or from DHCP) - only end devices have one
        DnsServerInput = _device is EndDevice endDevice && networkInterface is not null
            ? endDevice.Dns.ServerOf(networkInterface)?.ToString() ?? string.Empty
            : string.Empty;

        AddressError = null;   // a new port - no old error

        // Step 23: Static or DHCP for this port (filled from the port - NOT a user change, see OnIpModeIndexChanged)
        _isLoadingIpMode = true;
        IpModeIndex = _device is not null && networkInterface is not null && _simulation.UsesDhcp(_device, networkInterface) ? 1 : 0;
        _isLoadingIpMode = false;
        DhcpStatusText = _device is not null && networkInterface is not null ? _simulation.GetDhcpStatus(_device, networkInterface) : null;
    }

    // Purpose:       Runs every time SelectedPort changes (CommunityToolkit calls it - "partial" = the generated
    //                property's setter has a hook with this exact name, and this is our body for it).
    // Precondition:  receives value - the newly picked line, or null.
    // Postcondition: returns nothing - when the USER picked a port, the boxes show its values; during a reload, nothing.
    partial void OnSelectedPortChanged(DeviceInterfaceItem? value)
    {
        // "!" = NOT: only when it is not the reload (LoadInterfaces decides by itself whether to fill the boxes)
        if (!_isReloading)
        {
            FillIPv4Inputs();
        }
    }

    // Purpose:       Step 10 - runs when a port's settings changed (its address, mask or gateway).
    // Precondition:  receives sender, e - the event's values (not used); called by IDeviceService.InterfacesChanged.
    // Postcondition: returns nothing - when the panel is open, its port lines were built again (the cards show the new IP).
    private void OnInterfacesChanged(object? sender, EventArgs e)
    {
        if (IsOpen)
        {
            LoadInterfaces();
        }
    }

    // Purpose:       Runs when another network becomes the open one (a project opened / closed).
    // Precondition:  receives sender, e - the event's values (not used); called by CurrentNetworkChanged.
    // Postcondition: returns nothing - the panel is closed (the device belonged to the old network).
    private void OnCurrentNetworkChanged(object? sender, EventArgs e) => Close();

    // Purpose:       Runs when a cable was added or removed.
    // Precondition:  receives sender, e - the event's values (not used); called by ConnectionsChanged.
    // Postcondition: returns nothing - when the panel is open, its port lines were built again ("connected to" / status).
    private void OnConnectionsChanged(object? sender, EventArgs e)
    {
        if (IsOpen)
        {
            LoadInterfaces();
        }
    }

    // Purpose:       Runs when devices on the canvas changed (moved, renamed, removed).
    // Precondition:  receives sender, e - the event's values (not used); called by ItemsChanged.
    // Postcondition: returns nothing - if the shown device was removed, the panel is closed; otherwise its port lines were
    //                built again (a removed NEIGHBOUR removes its cables too, which changes "connected to").
    private void OnItemsChanged(object? sender, EventArgs e)
    {
        // The panel is closed - nothing to update
        if (_device is null)
        {
            return;   // stop here
        }

        // "?." = if there is no open network the answer is null; "!= true" = so null and false both count as "not there".
        // The shown device is no longer in the network (it was deleted) - close the panel
        if (_applicationState.CurrentNetwork?.ContainsDevice(_device) != true)
        {
            Close();
            return;   // stop here
        }

        // Still there - refresh its port lines. (The name box is NOT refreshed here, so a move while the user types
        // does not wipe what they typed)
        LoadInterfaces();
    }
}
