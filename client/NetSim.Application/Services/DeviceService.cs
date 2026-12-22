using System;                        // brings in ArgumentNullException and StringComparison (how to compare text)
using System.Linq;                   // brings in Any - "is there at least one item in the list that passes this test?"
using NetSim.Application.Canvas;     // brings in ICanvasItemsState, CanvasItem, CanvasPoint - the canvas positions
using NetSim.Application.Common;     // brings in OperationResult and OperationErrorType - success / failure answers
using NetSim.Application.State;      // brings in IApplicationState - the open network, and the "unsaved changes" flag
using NetSim.Core.Common.Exceptions; // brings in DomainException - the error Core throws when a rule is broken (step 10)
using NetSim.Core.Devices;           // brings in NetworkDevice, DeviceType, NetworkDeviceFactory, DeviceTypeRegistry
using NetSim.Core.Networking;        // brings in NetworkInterface, IPv4Address, SubnetMask, Ipv4InterfaceConfiguration (step 10)
using NetSim.Core.Routing;           // brings in RouteEntry and StaticRoute - a router's routing table (step 21)
using NetSim.Core.Switching;         // brings in SwitchPortMode, SwitchPortVlanSettings, AllowedVlans (step 22)
using NetSim.Core.Dhcp;              // brings in DhcpPool (step 23)
using NetSim.Core.Dns;               // brings in DnsRecord (step 24)
using NetSim.Core.Web;               // brings in WebPage (step 25)
using System.Collections.Generic;    // brings in IReadOnlyList (step 21)
using NetSim.Core.Topology;          // brings in Network - all the devices and cables of the project

namespace NetSim.Application.Services;   // the "address" of this file: the Services part of the Application layer

// The class that does the work of IDeviceService.
// Changes from the reference project:
//   - Adding a device also puts it on the canvas in the same call (there the screen had to do the two
//     steps by itself, and could forget one).
//   - Moving goes through here too, so a move also marks the project "unsaved".
//   - An empty or taken name comes back as a failure answer instead of an exception.
//   - The default name takes the lowest FREE number ("Router0", "Router1"...), so deleting a device
//     and adding a new one can't produce two devices with the same name.
//   - Step 10 adds the port address / gateway methods: one address per port, a mask instead of a prefix length,
//     one gateway method (null = remove). Step 11 adds the port on / off method (through the Network, so the cable updates too).
// "sealed" = no other class can inherit from it; ": IDeviceService" = it does everything the interface lists
public sealed class DeviceService : IDeviceService
{
    // "private readonly" = only this class sees them, and they are set once (in the constructor) and never replaced
    private readonly IApplicationState _applicationState;   // the open network, and the "unsaved changes" flag
    private readonly ICanvasItemsState _canvasItems;        // where every device is drawn on the canvas

    // Purpose:       Builds the service.
    // Precondition:  receives applicationState - the app's "what is open" state; canvasItems - the canvas positions
    //                (both passed in by the DI container; neither may be null).
    // Postcondition: returns nothing (a constructor) - the service is ready to use.
    public DeviceService(IApplicationState applicationState, ICanvasItemsState canvasItems)
    {
        // If either one is missing (null), stop right away with a clear error
        ArgumentNullException.ThrowIfNull(applicationState);
        ArgumentNullException.ThrowIfNull(canvasItems);

        _applicationState = applicationState;   // keep the open-network state, to use in every method
        _canvasItems = canvasItems;             // keep the canvas positions, to use in every method
    }

    // Purpose:       Adds a new device to the open network and puts it on the canvas.
    // Precondition:  receives deviceType - the kind; center - the world point for the device's middle;
    //                name - a name, or null to pick a free one.
    // Postcondition: returns success + the new device (network + canvas + "unsaved"), or failure + why (nothing changed).
    public OperationResult<NetworkDevice> AddDevice(DeviceType deviceType, CanvasPoint center, string? name = null)
    {
        // "is not { } network" = if CurrentNetwork is null -> go inside the "if"; if it is NOT null, it is kept in the
        // new variable "network" for the rest of the method. No network = no project is open = nothing to add to
        if (_applicationState.CurrentNetwork is not { } network)
        {
            // Hand back a failure: the kind of problem (InvalidState = "can't do this right now") + a message for the screen
            return OperationResult<NetworkDevice>.Failure(OperationErrorType.InvalidState, "No project is open. Open or create a project before adding devices.");
        }

        // "a ?? b" = a, but if a is null then b. No name was given -> pick a free one like "Router0" (GenerateDefaultName, below)
        var resolvedName = name ?? GenerateDefaultName(network, deviceType);

        // Check the name: is it empty? is it taken? ValidateName (below) returns null when it is fine, or a problem.
        // "excludedDevice: null" = a named argument: no device is excluded - EVERY device's name counts as taken
        var nameError = ValidateName(network, resolvedName, excludedDevice: null);

        // "is not null" = there IS a problem with the name - hand it back as a failure; nothing was changed
        if (nameError is not null)
        {
            // nameError is a "nullable" pair; ".Value" takes the pair out of it: its ErrorType and its ErrorMessage
            return OperationResult<NetworkDevice>.Failure(nameError.Value.ErrorType, nameError.Value.ErrorMessage);
        }

        // Build the device with all its starting ports (e.g. a switch gets 8 ports) - NetworkDeviceFactory from step 1.
        // Trim() = the name without spaces at its start and end
        var device = NetworkDeviceFactory.Create(deviceType, resolvedName.Trim());

        // Put the device into the network (Network.AddDevice, step 1)
        network.AddDevice(device);

        // The user chose where the MIDDLE of the device goes, but the canvas item keeps its TOP-LEFT corner,
        // so we move back by half the width and half the height
        var size = CanvasItem.DefaultDeviceSize;                                                // the size of every device on the canvas (96 x 72)
        var topLeft = new CanvasPoint(center.X - size.Width / 2, center.Y - size.Height / 2);   // middle - half size = top-left corner

        // Put the device's item on the canvas, with the SAME id as the device - that id is what joins the two.
        // device.Name = its label; device.DeviceType = for the icon
        _canvasItems.AddItem(new CanvasItem(device.Id, device.Name, topLeft, size, device.DeviceType));

        // The project now has a change that was not saved (the screen can ask "save before leaving?")
        _applicationState.MarkCurrentProjectDirty();

        // Hand back a success, with the new device inside it
        return OperationResult<NetworkDevice>.Success(device);
    }

    // Purpose:       Moves a device to a new place on the canvas.
    // Precondition:  receives device - the device (in the open network); newPosition - its new top-left corner (world).
    // Postcondition: returns success (item moved + "unsaved"), or failure + why (nothing changed).
    public OperationResult MoveDevice(NetworkDevice device, CanvasPoint newPosition)
    {
        // If no device was passed in (null), stop right away with a clear error
        ArgumentNullException.ThrowIfNull(device);

        // Is a project open, and is the device in its network? CheckDeviceInOpenNetwork (below) returns null when yes,
        // or the failure answer when no. "out _" = it also hands back the network, but here we don't need it
        var failure = CheckDeviceInOpenNetwork(device, out _);

        // There is a problem - hand it back; nothing was changed
        if (failure is not null)
        {
            return failure;
        }

        // Move the device's item. "!" = NOT: MoveItem returns false when the device has no item on the canvas.
        // That should never happen, but if it does we say so instead of hiding it
        if (!_canvasItems.MoveItem(device.Id, newPosition))
        {
            return OperationResult.Failure(OperationErrorType.NotFound, $"Device '{device.Name}' is not on the canvas.");
        }

        // The project now has a change that was not saved
        _applicationState.MarkCurrentProjectDirty();

        // Hand back a success (nothing else to return)
        return OperationResult.Success();
    }

    // Purpose:       Gives a device a new name (in the network and under its icon).
    // Precondition:  receives device - the device (in the open network); newName - the new name (not empty, free).
    // Postcondition: returns success (new name on both + "unsaved"), or failure + why (nothing changed).
    public OperationResult RenameDevice(NetworkDevice device, string newName)
    {
        // If no device was passed in (null), stop right away with a clear error
        ArgumentNullException.ThrowIfNull(device);

        // Is a project open, and is the device in its network? "out var network" = also hand the network back to us
        var failure = CheckDeviceInOpenNetwork(device, out var network);

        // There is a problem - hand it back; nothing was changed
        if (failure is not null)
        {
            return failure;
        }

        // Check the new name. "excludedDevice: device" = the device itself may keep its own name (renaming "PC0" to
        // "pc0" must not fail just because "PC0" exists). "network!" = "!" tells the compiler "I know this is not null"
        // - true here, because CheckDeviceInOpenNetwork just passed
        var nameError = ValidateName(network!, newName, excludedDevice: device);

        // There is a problem with the name - hand it back; nothing was changed
        if (nameError is not null)
        {
            return OperationResult.Failure(nameError.Value.ErrorType, nameError.Value.ErrorMessage);
        }

        // The new name without spaces at its start and end
        var trimmed = newName.Trim();

        device.Rename(trimmed);                       // the name of the device in the network (NetworkDevice.Rename)
        _canvasItems.RenameItem(device.Id, trimmed);  // the text under its icon on the canvas - so the two always match

        // The project now has a change that was not saved
        _applicationState.MarkCurrentProjectDirty();

        // Hand back a success
        return OperationResult.Success();
    }

    // Purpose:       Removes a device from the open network and from the canvas, with all its cables.
    // Precondition:  receives device - the device to remove (in the open network).
    // Postcondition: returns success (device, cables and item gone + "unsaved"), or failure + why (nothing changed).
    public OperationResult RemoveDevice(NetworkDevice device)
    {
        // If no device was passed in (null), stop right away with a clear error
        ArgumentNullException.ThrowIfNull(device);

        // Is a project open, and is the device in its network? Also hand the network back to us
        var failure = CheckDeviceInOpenNetwork(device, out var network);

        // There is a problem - hand it back; nothing was changed
        if (failure is not null)
        {
            return failure;
        }

        // Remove the device from the network. Network.RemoveDevice (step 1) first unplugs and removes every cable on
        // it, so no cable is left pointing at a device that is gone
        network!.RemoveDevice(device);

        // Take its item off the canvas too
        _canvasItems.RemoveItem(device.Id);

        // The project now has a change that was not saved
        _applicationState.MarkCurrentProjectDirty();

        // Hand back a success
        return OperationResult.Success();
    }

    // ----- Port IPv4 settings (step 10) -----

    // Raised after a port's settings changed (see IDeviceService). "public" = the interface promised it to everyone.
    // Only this class can raise it - inside ApplyInterfaceChange, below
    public event EventHandler? InterfacesChanged;

    // Purpose:       Gives a port an IPv4 address and subnet mask (replacing any it had).
    // Precondition:  receives networkInterface - the port (its device in the open network); address - the address;
    //                subnetMask - the mask.
    // Postcondition: returns success (new address + "unsaved" + InterfacesChanged; an old gateway that is no longer in
    //                the port's network is removed), or failure + why (nothing changed).
    public OperationResult SetInterfaceIPv4Configuration(NetworkInterface networkInterface, IPv4Address address, SubnetMask subnetMask)
    {
        // ApplyInterfaceChange (below) does the checks and the "after" work; here we only say WHAT to change.
        // "() => { ... }" = a small function with no inputs, handed over to be run later - only if the checks pass
        return ApplyStaticIpChange(networkInterface, () =>
        {
            // Build the settings. Create (part 10.3) checks every rule and throws DomainException if one is broken.
            // It runs BEFORE anything is changed - so a bad address leaves the port exactly as it was
            var configuration = Ipv4InterfaceConfiguration.Create(address, subnetMask);

            // Remember the port's current gateway (or null) - the new address may move the port to another network
            var oldGateway = networkInterface.IPv4DefaultGateway;

            // Give the port its new address and mask (part 10.4)
            networkInterface.SetIPv4Configuration(configuration);

            // There was a gateway - check it again against the NEW address, with the port's own rules (part 10.4)
            if (oldGateway is not null)
            {
                try
                {
                    networkInterface.SetIPv4DefaultGateway(oldGateway);   // still in the network -> it simply stays
                }
                catch (DomainException)
                {
                    networkInterface.SetIPv4DefaultGateway(null);         // not in the new network any more -> remove it
                }
            }
        });
    }

    // Purpose:       Removes a port's IPv4 address and mask - and its default gateway with them.
    // Precondition:  receives networkInterface - the port (its device in the open network).
    // Postcondition: returns success (no address, no gateway + "unsaved" + InterfacesChanged), or failure + why.
    // "=>" = the whole method is this one call; "() => networkInterface.ClearIPv4Configuration()" = what to change (part 10.4)
    public OperationResult ClearInterfaceIPv4Configuration(NetworkInterface networkInterface) =>
        ApplyStaticIpChange(networkInterface, () => networkInterface.ClearIPv4Configuration());

    // Purpose:       Sets a port's default gateway, or removes it.
    // Precondition:  receives networkInterface - the port (its device in the open network); gateway - an address, or null.
    // Postcondition: returns success (gateway set / removed + "unsaved" + InterfacesChanged), or failure + why
    //                (ValidationError carries the port's rule, e.g. "not in this port's network") - nothing changed.
    public OperationResult SetInterfaceIPv4DefaultGateway(NetworkInterface networkInterface, IPv4Address? gateway) =>
        ApplyStaticIpChange(networkInterface, () => networkInterface.SetIPv4DefaultGateway(gateway));


    // ----- Port on / off (step 11) -----

    // Purpose:       Turns a port on or off.
    // Precondition:  receives networkInterface - the port (its device in the open network); enabled - true = on, false = off.
    // Postcondition: returns success (on / off as asked, its cable's link worked out again + "unsaved" + InterfacesChanged),
    //                or failure + why (InvalidState / NotFound) - then nothing changed.
    // "=>" = the whole method is this one call. ApplyInterfaceChange (below) does the checks and the "after" work;
    // "() => ..." = WHAT to change: ask the open network to turn the port on / off (Network.SetInterfaceEnabled, part 11.1).
    // The Network - not the port - because it also brings the cable and the port at the other end Up or Down.
    // "CurrentNetwork!" = "!" tells the compiler "I know it is not null" - true, because this runs only after
    // ApplyInterfaceChange checked that a project is open
    public OperationResult SetInterfaceEnabled(NetworkInterface networkInterface, bool enabled) =>
        ApplyInterfaceChange(networkInterface, () => _applicationState.CurrentNetwork!.SetInterfaceEnabled(networkInterface, enabled));

    // Purpose:       Step 23 - an address typed BY HAND: refused on a port that gets its address from DHCP (the DHCP
    //                client would only overwrite it), otherwise the same as ApplyInterfaceChange.
    // Precondition:  receives networkInterface - the port; change - what to do to it.
    // Postcondition: returns failure (InvalidState) for a DHCP port - nothing changed; otherwise ApplyInterfaceChange's
    //                answer.
    private OperationResult ApplyStaticIpChange(NetworkInterface networkInterface, Action change)
    {
        ArgumentNullException.ThrowIfNull(networkInterface);   // null is not allowed

        // "is EndDevice endDevice" = the port's device is a PC / laptop / server - keep it as one
        if (networkInterface.Device is EndDevice endDevice && endDevice.Dhcp.Uses(networkInterface))
        {
            return OperationResult.Failure(OperationErrorType.InvalidState,
                $"{networkInterface.ShortName} gets its address from DHCP - choose Static to type one by hand.");
        }

        return ApplyInterfaceChange(networkInterface, change);
    }

    // Purpose:       The shared work around every port change: check, change, mark "unsaved", raise InterfacesChanged.
    // Precondition:  receives networkInterface - the port to change (not null);
    //                change - WHAT to do to it; it may throw DomainException when a rule is broken.
    // Postcondition: returns success (the change was made, the project is marked "unsaved", InterfacesChanged was
    //                raised), or failure: InvalidState (no project) / NotFound (the port's device is not in the open
    //                network) / ValidationError (a rule was broken - its message) - then nothing was changed.
    // "Action" = a function with no inputs and no result - the "what to change" each method above hands over
    private OperationResult ApplyInterfaceChange(NetworkInterface networkInterface, Action change)
    {
        // If no port was passed in (null), stop right away with a clear error
        ArgumentNullException.ThrowIfNull(networkInterface);

        // A port belongs to a device (networkInterface.Device) - is a project open, and is that device in its network?
        // The same check RenameDevice uses (CheckDeviceInOpenNetwork, below). "out _" = we don't need the network here
        var failure = CheckDeviceInOpenNetwork(networkInterface.Device, out _);

        // There is a problem - hand it back; nothing was changed
        if (failure is not null)
        {
            return failure;
        }

        // "try" = run this; if a DomainException is thrown inside it, jump to "catch" instead of crashing
        try
        {
            change();   // run the change the caller handed over
        }
        catch (DomainException ex)   // "ex" = the thrown error; ex.Message = its text, e.g. "...is not in this port's network"
        {
            // A broken rule is an expected problem (the user typed something wrong) - hand it back as a failure answer,
            // and the panel will show the message in red
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        // The project now has a change that was not saved
        _applicationState.MarkCurrentProjectDirty();

        // Ring the bell: "a port changed". "?." = only if someone listens; this = who raised it; EventArgs.Empty = no details
        InterfacesChanged?.Invoke(this, EventArgs.Empty);

        // Hand back a success
        return OperationResult.Success();
    }

    // ----- A switch's MAC aging time (step 18) -----

    // Purpose:       Changes how long a switch remembers a MAC address (see IDeviceService).
    // Precondition:  receives networkSwitch - a switch of the open network (not null); seconds - the new time.
    // Postcondition: returns success (the new time is used, the project is marked "unsaved"), or failure + why.
    public OperationResult SetSwitchMacAgingTime(Switch networkSwitch, int seconds)
    {
        // If no switch was passed in (null), stop right away with a clear error
        ArgumentNullException.ThrowIfNull(networkSwitch);

        // Is a project open, and is this switch in its network? (the same check as RenameDevice)
        var failure = CheckDeviceInOpenNetwork(networkSwitch, out _);
        if (failure is not null)
        {
            return failure;
        }

        // "try" = the switch refuses 0 or less with a DomainException - turn it into a failure answer instead of a crash
        try
        {
            networkSwitch.SetMacAgingTime(seconds);
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        // The setting is saved with the project - so the project now has a change that was not saved
        _applicationState.MarkCurrentProjectDirty();
        return OperationResult.Success();
    }

    // ----- A router's routing table (step 21) -----

    // Purpose:       Gives every line of a router's routing table (see IDeviceService).
    // Precondition:  receives router (not null). On the UI thread.
    // Postcondition: returns the lines, sorted by network.
    public IReadOnlyList<RouteEntry> GetRoutingTable(Router router)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed
        return router.Routing.GetEntries(router.Interfaces);
    }

    // Purpose:       Adds a static route to a router (see IDeviceService).
    // Precondition:  receives router - a router of the open network; network, mask, nextHop.
    // Postcondition: returns success (the project is marked "unsaved") or failure + why - then nothing changed.
    public OperationResult AddStaticRoute(Router router, IPv4Address network, SubnetMask mask, IPv4Address nextHop)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed

        // Is a project open, and is this router in its network?
        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        // "try" = Core refuses a bad route with a DomainException (and the reason) - turn it into a failure answer
        try
        {
            router.AddStaticRoute(StaticRoute.Create(network, mask, nextHop));
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        // The routes are saved with the project - so the project now has a change that was not saved
        _applicationState.MarkCurrentProjectDirty();
        return OperationResult.Success();
    }

    // Purpose:       Removes a static route from a router (see IDeviceService).
    // Precondition:  receives router - a router of the open network; route.
    // Postcondition: returns success (the project is marked "unsaved") or failure + why.
    public OperationResult RemoveStaticRoute(Router router, StaticRoute route)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed
        ArgumentNullException.ThrowIfNull(route);

        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        // Not in the table (e.g. removed already) - nothing to do
        if (!router.RemoveStaticRoute(route))
        {
            return OperationResult.Failure(OperationErrorType.NotFound, $"The route {route} is not in the table.");
        }

        _applicationState.MarkCurrentProjectDirty();
        return OperationResult.Success();
    }

    // Purpose:       Turns a router's IP routing on or off (see IDeviceService).
    // Precondition:  receives router - a router of the open network; enabled.
    // Postcondition: returns success (the project is marked "unsaved" when the state changed) or failure + why.
    public OperationResult SetRouterIpRouting(Router router, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed

        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        // The same state as now - nothing changed, so nothing to save
        if (router.IpRoutingEnabled == enabled)
        {
            return OperationResult.Success();
        }

        router.SetIpRouting(enabled);
        _applicationState.MarkCurrentProjectDirty();
        return OperationResult.Success();
    }

    // ----- RIP (step 25.2) -----

    // Purpose:       The networks RIP can be turned on for (see IDeviceService).
    // Precondition:  receives router (not null). On the UI thread.
    // Postcondition: returns them with their state, sorted by network.
    public IReadOnlyList<(NetworkPrefix Prefix, bool IsEnabled)> GetRipNetworks(Router router)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed
        return ProtocolNetworks(router, router.Rip);   // step 25.7: shared with OSPF
    }

    // Purpose:       Turns RIP on or off for one network of a router (see IDeviceService).
    // Precondition:  receives router - a router of the open network; prefix; enabled.
    // Postcondition: returns success (the project is marked "unsaved" when the state changed) or failure + why.
    public OperationResult SetRouterRipNetwork(Router router, NetworkPrefix prefix, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed
        return SetProtocolNetwork(router, router.Rip, prefix, enabled);   // step 25.7: shared with OSPF
    }

    // Purpose:       Step 25.3 - turns the loop protection on or off (see IDeviceService).
    // Precondition:  receives router - a router of the open network; enabled.
    // Postcondition: returns success (the project is marked "unsaved" when the state changed) or failure + why.
    public OperationResult SetRouterRipLoopProtection(Router router, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed

        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        // The same state as now - nothing changed, so nothing to save
        if (router.Rip.LoopProtection == enabled)
        {
            return OperationResult.Success();
        }

        router.Rip.SetLoopProtection(enabled);
        _applicationState.MarkCurrentProjectDirty();
        return OperationResult.Success();
    }

    // Purpose:       Step 25.4 - turns the demo mode on or off (see IDeviceService).
    // Precondition:  receives router - a router of the open network; enabled.
    // Postcondition: returns success (the project is marked "unsaved" when the state changed) or failure + why.
    public OperationResult SetRouterRipFastTimers(Router router, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed

        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        // The same state as now - nothing changed, so nothing to save
        if (router.Rip.FastTimers == enabled)
        {
            return OperationResult.Success();
        }

        router.Rip.SetFastTimers(enabled);
        _applicationState.MarkCurrentProjectDirty();
        return OperationResult.Success();
    }

    // Purpose:       Step 25.4 - "send an update now" (see IDeviceService).
    // Precondition:  receives router - a router of the open network.
    // Postcondition: returns success (the update goes out at the next tick) or failure + why.
    public OperationResult SendRipUpdateNow(Router router)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed

        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        if (!router.Rip.IsRunning)
        {
            return OperationResult.Failure(OperationErrorType.InvalidState, "RIP is off on this router - tick at least one network first.");
        }

        router.Rip.SendNow();
        return OperationResult.Success();
    }

    // Purpose:       Step 25.4 - the RIP neighbors of a router (see IDeviceService).
    // Precondition:  receives router (not null). On the UI thread.
    // Postcondition: returns them, sorted by address.
    public IReadOnlyList<RipNeighbor> GetRipNeighbors(Router router)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed
        return router.Rip.Neighbors.OrderBy(n => n.Address.Value).ToList();
    }

    // ----- OSPF (step 25.7) -----

    // Purpose:       The networks OSPF can be turned on for (see IDeviceService).
    // Precondition:  receives router (not null). On the UI thread.
    // Postcondition: returns them with their state.
    public IReadOnlyList<(NetworkPrefix Prefix, bool IsEnabled)> GetOspfNetworks(Router router)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed
        return ProtocolNetworks(router, router.Ospf);
    }

    // Purpose:       Turns OSPF on or off for one network (see IDeviceService).
    // Precondition:  receives router; prefix; enabled.
    // Postcondition: returns success or failure + why.
    public OperationResult SetRouterOspfNetwork(Router router, NetworkPrefix prefix, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed
        return SetProtocolNetwork(router, router.Ospf, prefix, enabled);
    }

    // Purpose:       Sets the Router ID (see IDeviceService).
    // Precondition:  receives router; routerId - or null = automatic.
    // Postcondition: returns success (the project is marked "unsaved") or failure + why.
    public OperationResult SetRouterOspfRouterId(Router router, IPv4Address? routerId)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed

        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        // "try" = Core refuses a bad Router ID with a DomainException (and the reason)
        try
        {
            router.Ospf.SetManualRouterId(routerId);
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        _applicationState.MarkCurrentProjectDirty();
        return OperationResult.Success();
    }

    // Purpose:       Sets a port's cost (see IDeviceService).
    // Precondition:  receives router; port; cost - or null = the default.
    // Postcondition: returns success (the project is marked "unsaved") or failure + why.
    public OperationResult SetRouterOspfCost(Router router, NetworkInterface port, int? cost)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed
        ArgumentNullException.ThrowIfNull(port);

        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        try
        {
            router.Ospf.SetCost(port, cost);
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        _applicationState.MarkCurrentProjectDirty();
        return OperationResult.Success();
    }

    // Purpose:       The OSPF neighbors (see IDeviceService).
    // Precondition:  receives router (not null).
    // Postcondition: returns them sorted by Router ID.
    public IReadOnlyList<OspfNeighbor> GetOspfNeighbors(Router router)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed
        return router.Ospf.Neighbors.OrderBy(n => n.RouterId.Value).ToList();
    }

    // Purpose:       The OSPF map (see IDeviceService).
    // Precondition:  receives router (not null).
    // Postcondition: returns one letter per router, sorted by Router ID.
    public IReadOnlyList<OspfLsa> GetOspfDatabase(Router router)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed
        return router.Ospf.Database.OrderBy(l => l.RouterId.Value).ToList();
    }

    // Purpose:       Step 25.7 - the networks a routing protocol can be turned on for, and whether it is on (shared by RIP
    //                and OSPF - 🧩 the protocol is given as a RoutingProtocol, whichever kind it is).
    // Precondition:  receives router; protocol - one of its protocols.
    // Postcondition: returns the networks of the router's ports and those the protocol is on for, sorted by network.
    private static IReadOnlyList<(NetworkPrefix Prefix, bool IsEnabled)> ProtocolNetworks(Router router, RoutingProtocol protocol) =>
        router.Interfaces.Select(NetworkPrefix.OfPort).OfType<NetworkPrefix>()
            .Union(protocol.EnabledNetworks)              // "Union" = both lists together, each network once
            .OrderBy(p => p.Network.Value)
            .ThenBy(p => p.Mask.PrefixLength)
            .Select(p => (p, protocol.EnabledNetworks.Contains(p)))
            .ToList();

    // Purpose:       Step 25.7 - turns a routing protocol on or off for one network (shared by RIP and OSPF).
    // Precondition:  receives router - a router of the open network; protocol - one of its protocols; prefix; enabled.
    // Postcondition: returns success (the project is marked "unsaved" when the state changed) or failure + why.
    private OperationResult SetProtocolNetwork(Router router, RoutingProtocol protocol, NetworkPrefix prefix, bool enabled)
    {
        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        // A protocol works on the router's own networks only
        if (enabled && !router.Interfaces.Any(p => NetworkPrefix.OfPort(p) == prefix))
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, $"{prefix} is not a network of one of this router's ports.");
        }

        // "true" from Enable / Disable = the state really changed - so there is something to save
        if (enabled ? protocol.Enable(prefix) : protocol.Disable(prefix))
        {
            _applicationState.MarkCurrentProjectDirty();
        }

        return OperationResult.Success();
    }

    // ----- VLANs of a switch's ports (step 22) -----

    // Purpose:       Changes the VLAN settings of one switch port (see IDeviceService).
    // Precondition:  receives networkSwitch - a switch of the open network; port; mode; accessVlan; trunkAllowed.
    // Postcondition: returns success (InterfacesChanged raised, the project marked "unsaved") or failure + why.
    public OperationResult SetSwitchPortVlan(Switch networkSwitch, NetworkInterface port, SwitchPortMode mode, int accessVlan, string? trunkAllowed)
    {
        ArgumentNullException.ThrowIfNull(networkSwitch);   // null is not allowed
        ArgumentNullException.ThrowIfNull(port);

        var failure = CheckDeviceInOpenNetwork(networkSwitch, out _);
        if (failure is not null)
        {
            return failure;
        }

        // "try" = Core refuses a bad VLAN number / list, or a port of another device, with a DomainException
        try
        {
            // Access: the VLAN. Trunk: the allowed list - and the Access VLAN it had is remembered for switching back
            var settings = mode == SwitchPortMode.Access
                ? SwitchPortVlanSettings.Access(accessVlan)
                : SwitchPortVlanSettings.Trunk(AllowedVlans.Parse(trunkAllowed), networkSwitch.GetPortVlan(port).AccessVlan);

            networkSwitch.SetPortVlan(port, settings);
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        _applicationState.MarkCurrentProjectDirty();       // saved with the project
        InterfacesChanged?.Invoke(this, EventArgs.Empty);  // the port's card shows its new VLAN
        return OperationResult.Success();
    }

    // ----- A router's subinterfaces (step 22.2) -----

    // Purpose:       Adds a subinterface to a router (see IDeviceService).
    // Precondition:  receives router - a router of the open network; parent; vlan.
    // Postcondition: returns success (InterfacesChanged raised, the project marked "unsaved") or failure + why.
    public OperationResult AddRouterSubinterface(Router router, NetworkInterface parent, int vlan)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed
        ArgumentNullException.ThrowIfNull(parent);

        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        // "try" = Core refuses a bad port / VLAN / a second copy with a DomainException - turn it into a failure answer
        try
        {
            router.AddSubinterface(parent, vlan);
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        _applicationState.MarkCurrentProjectDirty();       // saved with the project, like every port
        InterfacesChanged?.Invoke(this, EventArgs.Empty);  // the new port appears in PORTS and in IP SETTINGS
        return OperationResult.Success();
    }

    // Purpose:       Removes a router's subinterface (see IDeviceService).
    // Precondition:  receives router - a router of the open network; subinterface.
    // Postcondition: returns success (InterfacesChanged raised, the project marked "unsaved") or failure + why.
    public OperationResult RemoveRouterSubinterface(Router router, NetworkInterface subinterface)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed
        ArgumentNullException.ThrowIfNull(subinterface);

        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        try
        {
            router.RemoveSubinterface(subinterface);
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        _applicationState.MarkCurrentProjectDirty();
        InterfacesChanged?.Invoke(this, EventArgs.Empty);  // the port's card and its IP SETTINGS line disappear
        return OperationResult.Success();
    }

    // ----- A router's DHCP pools (step 23) -----

    // Purpose:       Adds a DHCP pool (see IDeviceService).
    // Precondition:  receives router - a router of the open network; the pool's values.
    // Postcondition: returns success (the project is marked "unsaved") or failure + why - then nothing changed.
    public OperationResult AddDhcpPool(Router router, string name, IPv4Address network, SubnetMask mask, IPv4Address? gateway,
        IPv4Address? dns, IPv4Address? excludedFrom, IPv4Address? excludedTo, TimeSpan leaseTime)
    {
        ArgumentNullException.ThrowIfNull(router);   // null is not allowed

        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        // "try" = Core refuses bad values (DhcpPool.Create) or a second copy / too many (AddPool) with a DomainException
        try
        {
            router.DhcpServer.AddPool(DhcpPool.Create(name, network, mask, gateway, dns, excludedFrom, excludedTo, leaseTime));
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        _applicationState.MarkCurrentProjectDirty();   // the pools are saved with the project
        return OperationResult.Success();
    }

    // Purpose:       Removes a DHCP pool (see IDeviceService).
    // Precondition:  receives router; name.
    // Postcondition: returns success (the project is marked "unsaved") or failure + why.
    public OperationResult RemoveDhcpPool(Router router, string name)
    {
        ArgumentNullException.ThrowIfNull(router);

        var failure = CheckDeviceInOpenNetwork(router, out _);
        if (failure is not null)
        {
            return failure;
        }

        if (!router.DhcpServer.RemovePool(name))
        {
            return OperationResult.Failure(OperationErrorType.NotFound, $"There is no pool named {name}.");
        }

        _applicationState.MarkCurrentProjectDirty();
        return OperationResult.Success();
    }

    // ----- DNS (step 24) -----

    // Purpose:       Sets (or removes) a port's typed DNS server (see IDeviceService).
    // Precondition:  receives networkInterface; server.
    // Postcondition: returns success (InterfacesChanged raised, the project marked "unsaved") or failure + why.
    // ApplyStaticIpChange (step 23) refuses a DHCP port - its DNS server comes from DHCP
    public OperationResult SetInterfaceDnsServer(NetworkInterface networkInterface, IPv4Address? server)
    {
        ArgumentNullException.ThrowIfNull(networkInterface);   // null is not allowed

        // Only PCs, laptops and servers ask DNS. "is not EndDevice endDevice" = not one - otherwise keep it as one
        if (networkInterface.Device is not EndDevice endDevice)
        {
            return OperationResult.Failure(OperationErrorType.InvalidState, $"{networkInterface.Device.Name} does not use a DNS server.");
        }

        return ApplyStaticIpChange(networkInterface, () => endDevice.Dns.SetTypedServer(networkInterface, server));
    }

    // Purpose:       Adds an A record (see IDeviceService).
    // Precondition:  receives server - a Server of the open network; name; address; rememberFor.
    // Postcondition: returns success (the project is marked "unsaved") or failure + why.
    public OperationResult AddDnsRecord(Server server, string name, IPv4Address address, TimeSpan rememberFor)
    {
        ArgumentNullException.ThrowIfNull(server);   // null is not allowed

        var failure = CheckDeviceInOpenNetwork(server, out _);
        if (failure is not null)
        {
            return failure;
        }

        // "try" = Core refuses a bad record (DnsRecord.Create) or a second one / too many (AddRecord) with a DomainException
        try
        {
            server.DnsServer.AddRecord(DnsRecord.Create(name, address, rememberFor));
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        _applicationState.MarkCurrentProjectDirty();   // the records are saved with the project
        return OperationResult.Success();
    }

    // Purpose:       Removes a record (see IDeviceService).
    // Precondition:  receives server; name.
    // Postcondition: returns success (the project is marked "unsaved") or failure + why.
    public OperationResult RemoveDnsRecord(Server server, string name)
    {
        ArgumentNullException.ThrowIfNull(server);

        var failure = CheckDeviceInOpenNetwork(server, out _);
        if (failure is not null)
        {
            return failure;
        }

        if (!server.DnsServer.RemoveRecord(name))
        {
            return OperationResult.Failure(OperationErrorType.NotFound, $"There is no record for {name}.");
        }

        _applicationState.MarkCurrentProjectDirty();
        return OperationResult.Success();
    }

    // ----- Web server (step 25) -----

    // Purpose:       Adds a page to a Server's web server (see IDeviceService).
    // Precondition:  receives server - a Server of the open network; path; text.
    // Postcondition: returns success (the project is marked "unsaved") or failure + why.
    public OperationResult AddWebPage(Server server, string path, string text)
    {
        ArgumentNullException.ThrowIfNull(server);   // null is not allowed

        var failure = CheckDeviceInOpenNetwork(server, out _);
        if (failure is not null)
        {
            return failure;
        }

        // "try" = Core refuses a bad page (WebPage.Create) or a second one / too many (AddPage) with a DomainException
        try
        {
            server.WebServer.AddPage(WebPage.Create(path, text));
        }
        catch (DomainException ex)
        {
            return OperationResult.Failure(OperationErrorType.ValidationError, ex.Message);
        }

        _applicationState.MarkCurrentProjectDirty();   // the pages are saved with the project
        return OperationResult.Success();
    }

    // Purpose:       Removes a page from a Server's web server (see IDeviceService).
    // Precondition:  receives server; path.
    // Postcondition: returns success (the project is marked "unsaved") or failure + why.
    public OperationResult RemoveWebPage(Server server, string path)
    {
        ArgumentNullException.ThrowIfNull(server);

        var failure = CheckDeviceInOpenNetwork(server, out _);
        if (failure is not null)
        {
            return failure;
        }

        if (!server.WebServer.RemovePage(path))
        {
            return OperationResult.Failure(OperationErrorType.NotFound, $"There is no page {path}.");
        }

        _applicationState.MarkCurrentProjectDirty();
        return OperationResult.Success();
    }

    // ----- Inside helpers -----

    // Purpose:       Checks that a project is open and that a device belongs to its network.
    // Precondition:  receives device - the device to check (not null); network - an "out" box the function fills.
    // Postcondition: returns null when both are true (and network holds the open network), otherwise the failure
    //                answer: InvalidState (no project open) or NotFound (the device is not in the network).
    // "OperationResult?" = a failure answer, or null for "no failure"
    private OperationResult? CheckDeviceInOpenNetwork(NetworkDevice device, out Network? network)
    {
        // Fill the "out" box with the open network (null when no project is open) - the caller gets it too
        network = _applicationState.CurrentNetwork;

        // No project is open
        if (network is null)
        {
            return OperationResult.Failure(OperationErrorType.InvalidState, "No project is open.");
        }

        // The device is not in this network (e.g. it was already removed). ContainsDevice = Network's own check (step 1)
        if (!network.ContainsDevice(device))
        {
            return OperationResult.Failure(OperationErrorType.NotFound, $"Device '{device.Name}' was not found in the open network.");
        }

        // Both checks passed - no failure
        return null;
    }

    // Purpose:       Checks a device name: not empty, and not used by another device in the network.
    // Precondition:  receives network - the open network (not null); name - the name to check (may be null);
    //                excludedDevice - a device that may keep this name (itself, when renaming), or null.
    // Postcondition: returns null when the name is fine, or a pair (error type, message) describing the problem.
    // "(OperationErrorType ErrorType, string ErrorMessage)?" = two values travelling together (a "tuple"), or null.
    // "static" = it doesn't use this object's fields, only what it receives
    private static (OperationErrorType ErrorType, string ErrorMessage)? ValidateName(Network network, string? name, NetworkDevice? excludedDevice)
    {
        // null, "" or only spaces - not a name
        if (string.IsNullOrWhiteSpace(name))
        {
            // "( a, b )" = build the pair: ValidationError = "what the user typed breaks a rule" + the message
            return (OperationErrorType.ValidationError, "Device name cannot be empty.");
        }

        // The name without spaces at its start and end
        var trimmed = name.Trim();

        // Is there ANOTHER device with this name? Any(...) goes over all the devices and answers true if the test is
        // true for at least one. The test ("d => ...", d = one device):
        var taken = network.Devices.Any(d =>
            !ReferenceEquals(d, excludedDevice) &&                                // it is not the device being renamed ("ReferenceEquals" = the very same object)
            string.Equals(d.Name, trimmed, StringComparison.OrdinalIgnoreCase));  // and its name is the same, ignoring capital / small letters ("PC0" = "pc0")

        // The name is taken. It is not allowed, because later the terminal (part 5) and the AI find devices by name
        if (taken)
        {
            // Conflict = "it clashes with something that already exists"
            return (OperationErrorType.Conflict, $"A device named '{trimmed}' already exists.");
        }

        // No problem with the name
        return null;
    }

    // Purpose:       Picks a free default name for a new device: the kind's name + the lowest free number.
    // Precondition:  receives network - the open network (not null); deviceType - the kind of the new device.
    // Postcondition: returns a name no device in the network has yet, e.g. "Router0", "Switch2", "PC1".
    private static string GenerateDefaultName(Network network, DeviceType deviceType)
    {
        // The kind's screen name (from DeviceTypeRegistry, step 1), e.g. "Router" or "PC".
        // Replace(" ", string.Empty) = remove any spaces, so a name never has a space in it
        var prefix = DeviceTypeRegistry.Get(deviceType).DisplayName.Replace(" ", string.Empty);

        // Try the numbers 0, 1, 2... one by one. "for (start; ; step)" with NO condition in the middle = it does not
        // stop by itself - it stops only at the "return" below, when a free name is found
        for (var number = 0; ; number++)
        {
            // The name to try, e.g. "Router0". "$" puts the values inside {...} into the text
            var candidate = $"{prefix}{number}";

            // Does any device already have this name (ignoring capital / small letters)?
            var taken = network.Devices.Any(d => string.Equals(d.Name, candidate, StringComparison.OrdinalIgnoreCase));

            // Free - this is the name; stop and hand it back
            if (!taken)
            {
                return candidate;
            }
        }
        // Why "the lowest FREE number" and not "how many devices there are": with Router0 and Router1, deleting Router0
        // and counting would give "Router1" again - a duplicate. Searching for the lowest free number gives "Router0"
    }
}
