using System;                      // brings in EventHandler - the kind of the InterfacesChanged event (step 10)
using NetSim.Application.Canvas;   // brings in CanvasPoint - a place on the canvas
using NetSim.Application.Common;   // brings in OperationResult - a "success / failure + why" answer
using NetSim.Core.Devices;         // brings in NetworkDevice (a device) and DeviceType (its kind)
using NetSim.Core.Networking;      // brings in NetworkInterface (a port), IPv4Address and SubnetMask - step 10
using NetSim.Core.Routing;         // brings in RouteEntry and StaticRoute - a router's routing table (step 21)
using NetSim.Core.Switching;       // brings in SwitchPortMode - Access or Trunk (step 22)
using System.Collections.Generic;  // brings in IReadOnlyList (step 21)

namespace NetSim.Application.Services;   // the "address" of this file: the Services part of the Application layer

// The rules of devices: adding, moving, renaming and removing a device in the open project.
// It is the ONE door for these changes, and it keeps two things in step every time:
//   1. the device in the network (Core's Network - what the device IS and what it is plugged into);
//   2. its item on the canvas (ICanvasItemsState - WHERE it is drawn).
// So a device can never exist on the canvas without being in the network, or the other way round.
// Expected problems (no project open, empty or taken name, unknown device) come back as a failure answer
// (OperationResult) instead of an exception, so the screen can show a message instead of crashing.
// "interface" = a list of WHAT the class can do, without HOW (DeviceService does the work)
public interface IDeviceService
{
    // Purpose:       Adds a new device to the open network and puts it on the canvas.
    // Precondition:  receives deviceType - which kind of device to add (PC, Switch...);
    //                center - the world point the user clicked (the device's middle goes there);
    //                name - the device's name, or null (the default "= null") to pick a free one like "Router0".
    // Postcondition: returns an OperationResult<NetworkDevice>: success + the new device (it is in the network with its
    //                starting ports, its item is on the canvas, the project is marked "unsaved"), or failure + why
    //                (InvalidState: no project; ValidationError: empty name; Conflict: the name is taken) - then nothing changed.
    OperationResult<NetworkDevice> AddDevice(DeviceType deviceType, CanvasPoint center, string? name = null);

    // Purpose:       Moves a device to a new place on the canvas.
    // Precondition:  receives device - the device to move (it must be in the open network);
    //                newPosition - its new top-left corner, as a world point.
    // Postcondition: returns an OperationResult: success (the item is at the new place, the project is marked
    //                "unsaved"), or failure + why (InvalidState / NotFound) - then nothing changed.
    OperationResult MoveDevice(NetworkDevice device, CanvasPoint newPosition);

    // Purpose:       Gives a device a new name (in the network AND under its icon).
    // Precondition:  receives device - the device (it must be in the open network); newName - the new name
    //                (not empty, and not used by another device).
    // Postcondition: returns an OperationResult: success (the device and its item have the new, trimmed name, the
    //                project is marked "unsaved"), or failure + why (InvalidState / NotFound / ValidationError / Conflict).
    OperationResult RenameDevice(NetworkDevice device, string newName);

    // Purpose:       Removes a device from the open network and from the canvas, with all its cables.
    // Precondition:  receives device - the device to remove (it must be in the open network).
    // Postcondition: returns an OperationResult: success (the device, its cables and its item are gone, the project
    //                is marked "unsaved"), or failure + why (InvalidState / NotFound) - then nothing changed.
    OperationResult RemoveDevice(NetworkDevice device);

    // ----- Port IPv4 settings (step 10) -----

    // Raised after a port's settings changed (its address, mask or gateway; in step 11 also on / off).
    // The Device Properties panel listens to it, to show the new values.
    // "event" = others can only listen ("+=") or stop listening ("-="); only the service can raise it.
    // "EventHandler" = the listener gets (sender, EventArgs) - no extra details; "?" = may have no listeners (null)
    event EventHandler? InterfacesChanged;

    // Purpose:       Gives a port an IPv4 address and subnet mask (replacing any it had).
    // Precondition:  receives networkInterface - the port (its device must be in the open network);
    //                address - the address, e.g. 192.168.1.10; subnetMask - the mask, e.g. 255.255.255.0.
    // Postcondition: returns an OperationResult: success (the port has the new address and mask, the project is marked
    //                "unsaved", InterfacesChanged was raised), or failure + why (InvalidState: no project;
    //                NotFound: the port is not in the open network; ValidationError: the address can't be used with
    //                this mask - e.g. it is the network or broadcast address) - then nothing changed.
    OperationResult SetInterfaceIPv4Configuration(NetworkInterface networkInterface, IPv4Address address, SubnetMask subnetMask);

    // Purpose:       Removes a port's IPv4 address and mask - and its default gateway with them.
    // Precondition:  receives networkInterface - the port (its device must be in the open network).
    // Postcondition: returns an OperationResult: success (the port has no address and no gateway, the project is marked
    //                "unsaved", InterfacesChanged was raised), or failure + why (InvalidState / NotFound) - then nothing changed.
    OperationResult ClearInterfaceIPv4Configuration(NetworkInterface networkInterface);

    // Purpose:       Sets a port's default gateway, or removes it.
    // Precondition:  receives networkInterface - the port (its device must be in the open network);
    //                gateway - the router's address, or null to remove the gateway.
    // Postcondition: returns an OperationResult: success (the gateway is set / removed, the project is marked "unsaved",
    //                InterfacesChanged was raised), or failure + why (InvalidState / NotFound; ValidationError: the port
    //                has no address yet, or the gateway is not in the port's network, or it is the port's own address)
    //                - then nothing changed.
    OperationResult SetInterfaceIPv4DefaultGateway(NetworkInterface networkInterface, IPv4Address? gateway);

    // ----- Port on / off (step 11) -----

    // Purpose:       Turns a port on or off - like "no shutdown" / "shutdown" on a real router or switch.
    // Precondition:  receives networkInterface - the port (its device must be in the open network);
    //                enabled - true to turn it on, false to turn it off.
    // Postcondition: returns an OperationResult: success (the port is on / off; if a cable is plugged into it, the cable
    //                and both its ports are Up or Down again by the link rules; the project is marked "unsaved";
    //                InterfacesChanged was raised), or failure + why (InvalidState: no project; NotFound: the port is
    //                not in the open network) - then nothing changed.
    OperationResult SetInterfaceEnabled(NetworkInterface networkInterface, bool enabled);

    // ----- A switch's MAC aging time (step 18) -----

    // Purpose:       Changes how long a switch remembers a MAC address it has not heard from again.
    // Precondition:  receives networkSwitch - a switch of the open network; seconds - the new time, above 0.
    // Postcondition: returns an OperationResult: success (the switch and its table use the new time, the project is
    //                marked "unsaved"), or failure + why (InvalidState: no project; NotFound: the switch is not in the
    //                open network; ValidationError: 0 seconds or less) - then nothing changed.
    OperationResult SetSwitchMacAgingTime(Switch networkSwitch, int seconds);

    // ----- A router's routing table (step 21) -----

    // Purpose:       Gives every line of a router's routing table: its connected networks (C), its static routes (S), and
    //                (step 25.2) the routes it learned with RIP (R).
    // Precondition:  receives router - a router (not null).
    // Postcondition: returns the lines, sorted by network; an inactive static route has no port.
    IReadOnlyList<RouteEntry> GetRoutingTable(Router router);

    // Purpose:       Adds a static route to a router: "letters for this network go to that next hop".
    // Precondition:  receives router - a router of the open network; network, mask - the destination network;
    //                nextHop - the IP address of the next router.
    // Postcondition: returns an OperationResult: success (the route is in the table, the project is marked "unsaved"),
    //                or failure + why (InvalidState: no project; NotFound: the router is not in the open network;
    //                ValidationError: not a network address for that mask, a bad next hop, the next hop is the router's
    //                own address, the same route is there already, or the table is full) - then nothing changed.
    OperationResult AddStaticRoute(Router router, IPv4Address network, SubnetMask mask, IPv4Address nextHop);

    // Purpose:       Removes a static route from a router.
    // Precondition:  receives router - a router of the open network; route - one of its static routes.
    // Postcondition: returns an OperationResult: success (the route is gone, the project is marked "unsaved"), or
    //                failure + why (InvalidState / NotFound as above; NotFound: the route is not in the table).
    OperationResult RemoveStaticRoute(Router router, StaticRoute route);

    // Purpose:       Turns a router's "IP routing" on or off (off = it does not pass packets between networks).
    // Precondition:  receives router - a router of the open network; enabled - the new state.
    // Postcondition: returns an OperationResult: success (the project is marked "unsaved" when the state changed), or
    //                failure + why (InvalidState / NotFound as above).
    OperationResult SetRouterIpRouting(Router router, bool enabled);

    // ----- RIP (step 25.2) -----

    // Purpose:       Gives the networks RIP can be turned on for on a router, and whether it is on for each one.
    // Precondition:  receives router - a router (not null).
    // Postcondition: returns the networks of the router's ports, sorted by network - and also a network RIP is still on
    //                for although no port has it any more (so it can be turned off).
    IReadOnlyList<(NetworkPrefix Prefix, bool IsEnabled)> GetRipNetworks(Router router);

    // Purpose:       Turns RIP on or off on a router for one network (like the "network" command on Cisco).
    // Precondition:  receives router - a router of the open network; prefix - the network; enabled - the new state.
    // Postcondition: returns an OperationResult: success (the project is marked "unsaved" when the state changed), or
    //                failure + why (InvalidState / NotFound as above; ValidationError: turning RIP on for a network that
    //                is on none of the router's ports).
    OperationResult SetRouterRipNetwork(Router router, NetworkPrefix prefix, bool enabled);

    // Purpose:       Step 25.3 - turns a router's RIP loop protection (triggered updates, split horizon, poison reverse) on
    //                or off.
    // Precondition:  receives router - a router of the open network; enabled - the new state.
    // Postcondition: returns an OperationResult: success (the project is marked "unsaved" when the state changed), or
    //                failure + why (InvalidState / NotFound as above).
    OperationResult SetRouterRipLoopProtection(Router router, bool enabled);

    // Purpose:       Step 25.4 - turns a router's RIP demo mode (every time 6 times shorter) on or off.
    // Precondition:  receives router - a router of the open network; enabled - the new state.
    // Postcondition: returns an OperationResult: success (the project is marked "unsaved" when the state changed), or
    //                failure + why (InvalidState / NotFound as above).
    OperationResult SetRouterRipFastTimers(Router router, bool enabled);

    // Purpose:       Step 25.4 - "send an update now": the router tells its RIP table at the next tick.
    // Precondition:  receives router - a router of the open network.
    // Postcondition: returns an OperationResult: success, or failure + why (InvalidState / NotFound as above;
    //                InvalidState: RIP is not turned on for any network). Nothing is saved - nothing changed.
    OperationResult SendRipUpdateNow(Router router);

    // Purpose:       Step 25.4 - the neighbor routers a router hears RIP updates from.
    // Precondition:  receives router (not null).
    // Postcondition: returns them, sorted by address.
    IReadOnlyList<RipNeighbor> GetRipNeighbors(Router router);

    // ----- OSPF (step 25.7) -----

    // Purpose:       Gives the networks OSPF can be turned on for on a router, and whether it is on for each one (like
    //                GetRipNetworks).
    // Precondition:  receives router (not null).
    // Postcondition: returns them sorted by network.
    IReadOnlyList<(NetworkPrefix Prefix, bool IsEnabled)> GetOspfNetworks(Router router);

    // Purpose:       Turns OSPF on or off on a router for one network.
    // Precondition:  receives router - a router of the open network; prefix; enabled.
    // Postcondition: returns an OperationResult: success (the project is marked "unsaved" when the state changed), or
    //                failure + why (InvalidState / NotFound as above; ValidationError: a network on none of its ports).
    OperationResult SetRouterOspfNetwork(Router router, NetworkPrefix prefix, bool enabled);

    // Purpose:       Sets a router's OSPF Router ID by hand, or back to automatic.
    // Precondition:  receives router - a router of the open network; routerId - an address, or null = automatic.
    // Postcondition: returns an OperationResult: success (the project is marked "unsaved"), or failure + why
    //                (ValidationError: an address that can't be a Router ID).
    OperationResult SetRouterOspfRouterId(Router router, IPv4Address? routerId);

    // Purpose:       Sets the OSPF cost of a router's port by hand, or back to its default.
    // Precondition:  receives router - a router of the open network; port - one of its ports; cost - 1 to 65535, or null.
    // Postcondition: returns an OperationResult: success (the project is marked "unsaved"), or failure + why
    //                (ValidationError: out of range, or not this router's port).
    OperationResult SetRouterOspfCost(Router router, NetworkInterface port, int? cost);

    // Purpose:       The OSPF neighbors of a router, sorted by Router ID.
    // Precondition:  receives router (not null).
    // Postcondition: returns them.
    IReadOnlyList<OspfNeighbor> GetOspfNeighbors(Router router);

    // Purpose:       The OSPF map a router holds - one letter (LSA) per router, sorted by Router ID.
    // Precondition:  receives router (not null).
    // Postcondition: returns them.
    IReadOnlyList<OspfLsa> GetOspfDatabase(Router router);

    // ----- VLANs of a switch's ports (step 22) -----

    // Purpose:       Changes the VLAN settings of one switch port: Access in one VLAN, or Trunk with the VLANs it lets
    //                through.
    // Precondition:  receives networkSwitch - a switch of the open network; port - one of its ports; mode - Access or
    //                Trunk; accessVlan - the VLAN for Access (1 to 4094); trunkAllowed - for Trunk: "all", or a list like
    //                "10,20" / "10-30".
    // Postcondition: returns an OperationResult: success (the port uses the new settings, its card shows them -
    //                InterfacesChanged was raised - and the project is marked "unsaved"), or failure + why (InvalidState:
    //                no project; NotFound: the switch is not in the open network; ValidationError: a bad VLAN number or
    //                list, or a port of another device) - then nothing changed.
    OperationResult SetSwitchPortVlan(Switch networkSwitch, NetworkInterface port, SwitchPortMode mode, int accessVlan, string? trunkAllowed);

    // ----- A router's subinterfaces - "router on a stick" (step 22.2) -----

    // Purpose:       Adds a subinterface to a router: a virtual port for one VLAN on a physical Ethernet port, e.g.
    //                "GigabitEthernet0/0.10". It gets its IP address afterwards, like any port.
    // Precondition:  receives router - a router of the open network; parent - one of its physical Ethernet ports;
    //                vlan - the VLAN (1 to 4094).
    // Postcondition: returns an OperationResult: success (the subinterface exists, the cards and lists show it -
    //                InterfacesChanged was raised - and the project is marked "unsaved"), or failure + why (InvalidState /
    //                NotFound as above; ValidationError: not an Ethernet port, a bad VLAN, already there, too many).
    OperationResult AddRouterSubinterface(Router router, NetworkInterface parent, int vlan);

    // Purpose:       Removes a router's subinterface (with its IP address).
    // Precondition:  receives router - a router of the open network; subinterface - one of its subinterfaces.
    // Postcondition: returns an OperationResult: success (gone - InterfacesChanged raised, the project marked "unsaved"),
    //                or failure + why (ValidationError: not a subinterface of this router).
    OperationResult RemoveRouterSubinterface(Router router, NetworkInterface subinterface);

    // ----- A router's DHCP pools (step 23) -----

    // Purpose:       Adds a DHCP pool to a router's DHCP server.
    // Precondition:  receives router - a router of the open network; name; network, mask - the network it serves;
    //                gateway, dns - what the clients get (null for none); excludedFrom, excludedTo - the addresses NOT
    //                to hand out (both, or both null); leaseTime.
    // Postcondition: returns an OperationResult: success (the pool is used from now on, the project is marked
    //                "unsaved"), or failure + why (InvalidState / NotFound as above; ValidationError: a bad name /
    //                network / gateway / range / lease, the same name or network twice, too many pools).
    OperationResult AddDhcpPool(Router router, string name, IPv4Address network, SubnetMask mask, IPv4Address? gateway,
        IPv4Address? dns, IPv4Address? excludedFrom, IPv4Address? excludedTo, TimeSpan leaseTime);

    // Purpose:       Removes a DHCP pool from a router (its leases are forgotten).
    // Precondition:  receives router - a router of the open network; name - the pool's name.
    // Postcondition: returns success (gone, the project is marked "unsaved") or failure + why (NotFound: no such pool).
    OperationResult RemoveDhcpPool(Router router, string name);

    // ----- DNS (step 24) -----

    // Purpose:       Sets (or removes) the DNS server typed by hand for a port of a PC, laptop or server.
    // Precondition:  receives networkInterface - the port (its device in the open network); server - an address, or null
    //                for none.
    // Postcondition: returns an OperationResult: success (the project is marked "unsaved", InterfacesChanged was
    //                raised), or failure + why (InvalidState: no project / the port gets its settings from DHCP / not a
    //                PC, laptop or server; NotFound; ValidationError: not one device's address).
    OperationResult SetInterfaceDnsServer(NetworkInterface networkInterface, IPv4Address? server);

    // Purpose:       Adds an A record ("this name belongs to this address") to a Server's DNS server.
    // Precondition:  receives server - a Server of the open network; name; address; rememberFor - how long a PC may
    //                remember the answer.
    // Postcondition: returns an OperationResult: success (the name is answered from now on, the project is marked
    //                "unsaved"), or failure + why (ValidationError: a bad name / address / time, the name already has a
    //                record, too many records).
    OperationResult AddDnsRecord(Server server, string name, IPv4Address address, TimeSpan rememberFor);

    // Purpose:       Removes the record of a name from a Server's DNS server.
    // Precondition:  receives server - a Server of the open network; name.
    // Postcondition: returns success (gone, the project is marked "unsaved") or failure + why (NotFound: no such record).
    OperationResult RemoveDnsRecord(Server server, string name);

    // ----- Web server (step 25) -----

    // Purpose:       Adds a page to a Server's web server.
    // Precondition:  receives server - a Server of the open network; path - e.g. "/grades"; text - the page's text.
    // Postcondition: returns an OperationResult: success (browsers get it from now on, the project is marked
    //                "unsaved"), or failure + why (ValidationError: a bad path / text, the path already has a page, too
    //                many pages).
    OperationResult AddWebPage(Server server, string path, string text);

    // Purpose:       Removes a page from a Server's web server.
    // Precondition:  receives server - a Server of the open network; path.
    // Postcondition: returns success (gone, the project is marked "unsaved") or failure + why (NotFound: no such page).
    OperationResult RemoveWebPage(Server server, string path);
}
