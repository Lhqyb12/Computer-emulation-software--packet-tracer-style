using NetSim.Core.Devices;       // NetworkDeviceFactory, DeviceType, NetworkDevice
using NetSim.Core.Networking;    // NetworkInterface, ConnectionType, MacAddress
using NetSim.Core.Persistence;   // NetworkSnapshotWriter, NetworkSnapshotReader (the MAC address is saved - step 17.1)
using NetSim.Core.Simulation;    // SimulationEngine, EthernetFrame, TestPayload, SimulationEventArgs
using NetSim.Core.Topology;      // Network

namespace NetSim.Core.Tests;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 17: tests of the simulation engine and of the way each kind of device receives a frame (🧩 polymorphism).
// Most tests run the engine WITHOUT its clock thread: they call Tick() themselves, one tick at a time, and give the engine
// "run it at once" as its owner thread - so every test is exact and fast. The last tests run the real clock thread (🧵).
public class SimulationEngineTests
{
    // ----- Building small networks -----

    // Purpose:       Adds a device of the given kind to the network.
    // Precondition:  receives network; kind; name.
    // Postcondition: returns the new device, with its starting ports.
    private static NetworkDevice Add(Network network, DeviceType kind, string name)
    {
        var device = NetworkDeviceFactory.Create(kind, name);
        network.AddDevice(device);
        return device;
    }

    // Purpose:       Finds a device's first free Ethernet port (one that has a MAC address and no cable yet).
    // Precondition:  receives device.
    // Postcondition: returns the port (the test fails if there is none).
    private static NetworkInterface FreePort(NetworkDevice device) =>
        device.Interfaces.First(p => p.MacAddress is not null && !p.IsConnected);

    // Purpose:       Connects two devices with a cable of the right kind, so the link is up.
    // Precondition:  receives network; a, b - the devices; crossover - true for two devices of the same kind (PC-PC).
    // Postcondition: returns the two ports that were used (a's, b's).
    private static (NetworkInterface A, NetworkInterface B) Cable(Network network, NetworkDevice a, NetworkDevice b, bool crossover = false)
    {
        var portA = FreePort(a);
        var portB = FreePort(b);
        network.Connect(portA, portB, crossover ? ConnectionType.CopperCrossover : ConnectionType.CopperStraightThrough);
        return (portA, portB);
    }

    // The engine of a test, and lists of everything it reported - filled by its events
    private sealed class Recorder
    {
        public SimulationEngine Engine { get; }
        public List<SimulationEventArgs> Sent { get; } = [];
        public List<SimulationEventArgs> Accepted { get; } = [];
        public List<SimulationEventArgs> Dropped { get; } = [];

        // Purpose:       Builds an engine whose "owner thread" runs the work at once, and records its events.
        // Precondition:  receives nothing.
        // Postcondition: returns nothing (a constructor).
        public Recorder()
        {
            Engine = new SimulationEngine(action => action());   // "run it at once" - no UI thread in a test
            Engine.FrameSent += (_, e) => Sent.Add(e);
            Engine.FrameAccepted += (_, e) => Accepted.Add(e);
            Engine.FrameDropped += (_, e) => Dropped.Add(e);
        }

        // Purpose:       Runs ticks until no frame is left on the cables (at most "limit" ticks).
        // Precondition:  receives limit - the most ticks to run.
        // Postcondition: returns nothing.
        public void RunUntilQuiet(int limit = 200)
        {
            for (int i = 0; i < limit && Engine.FramesInTransit > 0; i++)
                Engine.Tick();
        }
    }

    // Purpose:       Builds a broadcast test frame from a port.
    // Precondition:  receives from - the sending port.
    // Postcondition: returns the frame.
    private static EthernetFrame Broadcast(NetworkInterface from) =>
        new(from.MacAddress!.Value, MacAddress.Broadcast, new TestPayload(from.Device.Name));

    // ----- The way a frame travels -----

    [Fact]
    // Purpose:       Test - a frame takes exactly one tick to cross a cable.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_frame_takes_one_tick_to_cross_a_cable()
    {
        var network = new Network("Test");
        var pc1 = Add(network, DeviceType.Pc, "PC1");
        var pc2 = Add(network, DeviceType.Pc, "PC2");
        var (port1, _) = Cable(network, pc1, pc2, crossover: true);
        var r = new Recorder();

        r.Engine.Send(port1, Broadcast(port1));
        Assert.Single(r.Sent);                    // on the cable
        Assert.Empty(r.Accepted);                 // not arrived yet

        r.Engine.Tick();                          // one tick later
        Assert.Equal("PC2", Assert.Single(r.Accepted).Device.Name);
    }

    [Fact]
    // Purpose:       Test - a switch passes a broadcast on to every OTHER connected device, but never back to the sender.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_switch_floods_a_broadcast_to_every_other_device()
    {
        var network = new Network("Test");
        var sw = Add(network, DeviceType.Switch, "SW1");
        var pc1 = Add(network, DeviceType.Pc, "PC1");
        var pc2 = Add(network, DeviceType.Pc, "PC2");
        var pc3 = Add(network, DeviceType.Pc, "PC3");
        var (port1, _) = Cable(network, pc1, sw);
        Cable(network, pc2, sw);
        Cable(network, pc3, sw);
        var r = new Recorder();

        r.Engine.Send(port1, Broadcast(port1));
        r.RunUntilQuiet();

        // PC2 and PC3 received it - PC1 (the sender) did not get it back
        Assert.Equal(["PC2", "PC3"], r.Accepted.Select(e => e.Device.Name).Order().ToArray());
        Assert.Empty(r.Dropped);
    }

    [Fact]
    // Purpose:       Test - a frame for ONE device is taken by it and dropped by the others (the switch floods it, because
    //                PC2 has not sent anything yet, so the switch has not learned where it is - see SwitchLearningTests).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_frame_for_one_device_is_taken_only_by_it()
    {
        var network = new Network("Test");
        var sw = Add(network, DeviceType.Switch, "SW1");
        var pc1 = Add(network, DeviceType.Pc, "PC1");
        var pc2 = Add(network, DeviceType.Pc, "PC2");
        var pc3 = Add(network, DeviceType.Pc, "PC3");
        var (port1, _) = Cable(network, pc1, sw);
        var (port2, _) = Cable(network, pc2, sw);
        Cable(network, pc3, sw);
        var r = new Recorder();

        // To PC2's MAC address only
        r.Engine.Send(port1, new EthernetFrame(port1.MacAddress!.Value, port2.MacAddress!.Value, new TestPayload("PC1")));
        r.RunUntilQuiet();

        Assert.Equal("PC2", Assert.Single(r.Accepted).Device.Name);           // PC2 took it
        var drop = Assert.Single(r.Dropped);                                  // PC3 threw it away
        Assert.Equal("PC3", drop.Device.Name);
        Assert.Equal("not addressed to this device", drop.Reason);
    }

    [Fact]
    // Purpose:       Test - a router takes a broadcast but never passes it on to its other networks.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_router_takes_a_broadcast_but_does_not_pass_it_on()
    {
        var network = new Network("Test");
        var router = Add(network, DeviceType.Router, "R1");
        var pc1 = Add(network, DeviceType.Pc, "PC1");
        var pc2 = Add(network, DeviceType.Pc, "PC2");
        var (port1, _) = Cable(network, pc1, router, crossover: true);   // PC - router needs a crossover cable
        Cable(network, pc2, router, crossover: true);
        var r = new Recorder();

        r.Engine.Send(port1, Broadcast(port1));
        r.RunUntilQuiet();

        Assert.Equal("R1", Assert.Single(r.Accepted).Device.Name);   // the router took it
        Assert.DoesNotContain(r.Accepted, e => e.Device.Name == "PC2");   // and did not pass it to the other network
    }

    // ----- Frames that can't go -----

    [Fact]
    // Purpose:       Test - a port that is turned off sends nothing.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_turned_off_port_drops_the_frame()
    {
        var network = new Network("Test");
        var pc1 = Add(network, DeviceType.Pc, "PC1");
        var pc2 = Add(network, DeviceType.Pc, "PC2");
        var (port1, _) = Cable(network, pc1, pc2, crossover: true);
        network.SetInterfaceEnabled(port1, false);
        var r = new Recorder();

        r.Engine.Send(port1, Broadcast(port1));

        Assert.Equal("the port is turned off", Assert.Single(r.Dropped).Reason);
        Assert.Equal(0, r.Engine.FramesInTransit);
    }

    [Fact]
    // Purpose:       Test - a port with no cable sends nothing.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_port_without_a_cable_drops_the_frame()
    {
        var network = new Network("Test");
        var pc1 = Add(network, DeviceType.Pc, "PC1");
        var port1 = FreePort(pc1);
        var r = new Recorder();

        r.Engine.Send(port1, Broadcast(port1));

        Assert.Equal("no cable is plugged into the port", Assert.Single(r.Dropped).Reason);
    }

    [Fact]
    // Purpose:       Test - the wrong kind of copper cable (step 7) leaves the link down, and the frame can't go.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_wrong_cable_drops_the_frame()
    {
        var network = new Network("Test");
        var pc1 = Add(network, DeviceType.Pc, "PC1");
        var pc2 = Add(network, DeviceType.Pc, "PC2");
        var (port1, _) = Cable(network, pc1, pc2, crossover: false);   // two PCs need a crossover - this link is down
        var r = new Recorder();

        r.Engine.Send(port1, Broadcast(port1));

        Assert.Equal("the cable's link is down", Assert.Single(r.Dropped).Reason);
    }

    [Fact]
    // Purpose:       Test - a cable unplugged while the frame is on it loses the frame.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_cable_unplugged_on_the_way_loses_the_frame()
    {
        var network = new Network("Test");
        var pc1 = Add(network, DeviceType.Pc, "PC1");
        var pc2 = Add(network, DeviceType.Pc, "PC2");
        var (port1, _) = Cable(network, pc1, pc2, crossover: true);
        var r = new Recorder();

        r.Engine.Send(port1, Broadcast(port1));          // on the cable...
        network.RemoveConnection(port1.Connection!);     // ...and the cable is pulled out
        r.Engine.Tick();

        Assert.Empty(r.Accepted);
        Assert.Equal("the cable was unplugged on the way", Assert.Single(r.Dropped).Reason);
    }

    [Fact]
    // Purpose:       Test - two switches with two cables between them form a loop; a broadcast can't circle forever -
    //                it is dropped after MaxHops, and the cables end up empty.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void A_loop_does_not_go_on_forever()
    {
        var network = new Network("Test");
        var sw1 = Add(network, DeviceType.Switch, "SW1");
        var sw2 = Add(network, DeviceType.Switch, "SW2");
        var pc1 = Add(network, DeviceType.Pc, "PC1");
        var (port1, _) = Cable(network, pc1, sw1);
        Cable(network, sw1, sw2, crossover: true);   // switch - switch needs a crossover cable
        Cable(network, sw1, sw2, crossover: true);   // a second cable: the loop
        var r = new Recorder();

        r.Engine.Send(port1, Broadcast(port1));
        r.RunUntilQuiet(limit: SimulationEngine.MaxHops + 10);

        Assert.Equal(0, r.Engine.FramesInTransit);                                        // the loop died out
        Assert.Contains(r.Dropped, e => e.Reason!.Contains("loop"));                      // because of the hop limit
    }

    // ----- The MAC address is saved (step 17.1) -----

    [Fact]
    // Purpose:       Test - a saved and loaded network keeps every port's MAC address.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void Saving_and_loading_keeps_the_MAC_addresses()
    {
        var network = new Network("Test");
        var pc1 = Add(network, DeviceType.Pc, "PC1");
        var before = FreePort(pc1).MacAddress;

        var snapshot = NetworkSnapshotWriter.ToSnapshot(network, new Dictionary<NetSim.Core.Common.EntityId, (double, double)>());
        var loaded = NetworkSnapshotReader.FromSnapshot(snapshot);

        var after = loaded.Devices.Single().Interfaces.Single(p => p.MacAddress is not null).MacAddress;
        Assert.Equal(before, after);
    }

    // ----- The clock thread (🧵) -----

    [Fact]
    // Purpose:       Test - the real clock thread delivers frames by itself, and Pause stops it.
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    public void The_clock_thread_delivers_and_pause_stops_it()
    {
        var network = new Network("Test");
        var pc1 = Add(network, DeviceType.Pc, "PC1");
        var pc2 = Add(network, DeviceType.Pc, "PC2");
        var (port1, _) = Cable(network, pc1, pc2, crossover: true);

        // A real clock with fast ticks. The "owner thread" is a lock here - only one piece of work at a time, like a UI thread
        var owner = new object();
        int accepted = 0;
        using var engine = new SimulationEngine(action => { lock (owner) action(); }, TimeSpan.FromMilliseconds(5));
        engine.FrameAccepted += (_, _) => Interlocked.Increment(ref accepted);

        // Running: the frame arrives by itself, without anyone calling Tick
        engine.Start();
        engine.Send(port1, Broadcast(port1));
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref accepted) == 1, TimeSpan.FromSeconds(5)));

        // Paused: a new frame stays on the cable
        engine.Pause();
        Thread.Sleep(50);                                            // let a tick that already started finish
        engine.Send(port1, Broadcast(port1));
        Thread.Sleep(100);                                           // 20 ticks' worth of time
        Assert.Equal(1, Volatile.Read(ref accepted));
        Assert.Equal(1, engine.FramesInTransit);

        // Running again: it arrives
        engine.Start();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref accepted) == 2, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    // Purpose:       Test - many threads sending at the same moment, while the clock thread empties the queue: no frame
    //                is lost (the queue's lock works - producer-consumer).
    // Precondition:  receives nothing.
    // Postcondition: returns nothing - the test passes or fails.
    // "async Task" = the test can "await" (wait without blocking a thread) - xUnit waits for it to finish
    public async Task Many_threads_sending_at_once_lose_nothing()
    {
        var network = new Network("Test");
        var pc1 = Add(network, DeviceType.Pc, "PC1");
        var pc2 = Add(network, DeviceType.Pc, "PC2");
        var (port1, port2) = Cable(network, pc1, pc2, crossover: true);

        var owner = new object();
        int accepted = 0;
        using var engine = new SimulationEngine(action => { lock (owner) action(); }, TimeSpan.FromMilliseconds(1));
        engine.FrameAccepted += (_, _) => Interlocked.Increment(ref accepted);
        engine.Start();

        // 8 threads x 100 frames each, all at once
        const int threads = 8, perThread = 100;
        var senders = Enumerable.Range(0, threads).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < perThread; i++)
                engine.Send(port1, new EthernetFrame(port1.MacAddress!.Value, port2.MacAddress!.Value, new TestPayload("PC1")));
        })).ToArray();
        await Task.WhenAll(senders);   // wait until all 8 have finished sending (without blocking this thread)

        // Every single one arrives
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref accepted) == threads * perThread, TimeSpan.FromSeconds(10)),
            $"only {Volatile.Read(ref accepted)} of {threads * perThread} frames arrived");
    }
}
