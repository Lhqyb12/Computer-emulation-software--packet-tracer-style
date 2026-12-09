using System;                                    // IServiceProvider
using Microsoft.Extensions.DependencyInjection;  // ServiceCollection, AddSingleton, BuildServiceProvider
using NetSim.Application.DependencyInjection;    // AddApplicationServices
using NetSim.Application.Persistence;            // IProjectRepository
using NetSim.App.Persistence;                    // ServerProjectRepository, ServerClassroomService
using NetSim.Application.Services;               // IClassroomService
using NetSim.UI.DependencyInjection;             // AddUIServices
using NetSim.App.Services;                       // NetworkAutosaveService (step 15)
using NetSim.Application.State;                  // IAutosaveStatus (step 15.6)
using NetSim.Core.Simulation;                     // SimulationEngine (step 17)
using Avalonia.Threading;                         // Dispatcher - the engine hands its work to the UI thread (step 17)

namespace NetSim.App.Composition;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

/// <summary>
/// Builds the dependency-injection container for the simulator workspace (everything shown
/// after sign-in): the Application and UI services, and the classes that talk to the server - projects, networks
/// (step 15) and classes are stored on the server, in the database. Login/register stay outside this container; they
/// are plain view models constructed directly by <see cref="ViewModels.MainWindowViewModel"/>.
/// </summary>
// "static" = there is no object to create; the method is called directly on the class name
public static class CompositionRoot
{
    // Purpose: Registers all the workspace services and builds the DI container.
    // Input:   nothing.
    // Output:  the IServiceProvider that creates the workspace objects on request.
    // Builds the container and returns it. Called once, from App.OnFrameworkInitializationCompleted
    public static IServiceProvider BuildServiceProvider()
    {
        // ServiceCollection is just a list of "recipes" at this point - nothing gets built yet,
        // we're only registering how to build things when someone later asks for them
        var services = new ServiceCollection();

        // Each of these pulls in a whole batch of recipes written elsewhere - AddApplicationServices
        // from NetSim.Application (canvas/device/project services), AddUIServices from NetSim.UI
        // (ShellViewModel and the rest of the workspace screens). This file doesn't know the details
        // of what's being registered, it just imports both layers' service registrations wholesale
        services
            .AddApplicationServices()
            .AddUIServices();

        // "Whoever asks for IProjectRepository gets a ServerProjectRepository": the projects are stored
        // on the server, in the database, and belong to the signed-in user.
        // Scoped, not Singleton: it needs ICurrentUser (one per sign-in) for the token. A Singleton
        // would be built once, before anyone signed in, and would keep an empty token forever.
        // (Step 16.9: the old InMemoryProjectRepository, kept for testing without a server, was removed - it was unused.)
        services.AddScoped<IProjectRepository, ServerProjectRepository>();

        // Step 15: "whoever asks for INetworkRepository gets a ServerNetworkRepository" - the network of each project
        // is stored on the server (save-network / get-network). Scoped for the same reason: it needs ICurrentUser's token
        services.AddScoped<INetworkRepository, ServerNetworkRepository>();

        // Step 15: the autosave - one per sign-in (Scoped). When the sign-in "box" is disposed (sign-out), the box
        // disposes it too, and that stops its background thread
        services.AddScoped<NetworkAutosaveService>();

        // Step 15.6: "whoever asks for IAutosaveStatus gets THE SAME NetworkAutosaveService of this sign-in" - the
        // workspace screen (NetSim.UI) listens to its news through this interface. "sp => ..." = how to build it:
        // take the one that already exists in this box, instead of building a second autosave
        services.AddScoped<IAutosaveStatus>(sp => sp.GetRequiredService<NetworkAutosaveService>());

        // Step 17: the simulation engine - one per sign-in (Scoped), so sign-out (which disposes the box) stops its clock
        // thread. It is built HERE, in NetSim.App, because only this layer knows Avalonia: the engine's clock thread hands
        // every frame to the UI thread through Dispatcher.UIThread.Post - the only thread that may touch the network.
        // "_ => new ...(...)" = how to build it (it needs this one setting, so it can't be built automatically)
        services.AddScoped(_ => new SimulationEngine(action => Dispatcher.UIThread.Post(action)));

        // "Whoever asks for IClassroomService gets a ServerClassroomService": the classes, and their rules,
        // live on the server. Scoped for the same reason as above - it needs ICurrentUser's token.
        // (Step 16.9: the old local ClassroomService and its in-memory store were removed - they were unused.)
        services.AddScoped<IClassroomService, ServerClassroomService>();

        // Turns the recipe list into an actual live container that GetRequiredService<T>() can pull
        // built objects out of - this is the IServiceProvider MainWindowViewModel later uses
        return services.BuildServiceProvider();
    }
}
