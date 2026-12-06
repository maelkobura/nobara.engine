// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Loop;
using Nobara.Network.MemoryTransport;

namespace Nobara.Network.Tests.Samples;

/// <summary>
/// The client states of a fictional valley game, as the guide "Host a solo
/// game" shows them: a loading screen that starts the integrated server and
/// connects to it, another that joins a remote server, the game, and a screen
/// that tells why the game ended.
/// </summary>
internal static class ValleyStates
{
    public const string Menu = "state:valley.menu";
    public const string SoloLoading = "state:valley.solo_loading";
    public const string JoinLoading = "state:valley.join_loading";
    public const string Game = "state:valley.game";
    public const string Disconnected = "state:valley.disconnected";
    public const string Server = "state:valley.server";

    /// <summary>Gets the identifiers of the states, as <c>module.nobara</c> declares them on the client side.</summary>
    public static IReadOnlyList<string> All { get; } = [Menu, SoloLoading, JoinLoading, Game, Disconnected];

    /// <summary>Registers the state of the server, dedicated or integrated; called when the module initializes on the server.</summary>
    public static void RegisterServer(ModuleContext context)
    {
        IStateStack states = context.Resolve<IStateStack>();
        IWorldSessions sessions = context.Resolve<IWorldSessions>();
        IIntegratedServer server = context.Resolve<IIntegratedServer>();
        INetwork network = context.Resolve<INetwork>();
        states.Register(context, Server, () => new ServerState(states, sessions, server, network));
    }

    /// <summary>Registers the states; called when the module initializes on the client.</summary>
    public static ValleyFlow Register(ModuleContext context)
    {
        IStateStack states = context.Resolve<IStateStack>();
        var flow = new ValleyFlow(
            states,
            context.Resolve<IWorldSessions>(),
            context.Resolve<IIntegratedServer>(),
            context.Resolve<INetwork>());
        states.Register(context, Menu, () => new MenuState());
        states.Register(context, SoloLoading, () => new SoloLoadingState(flow));
        states.Register(context, JoinLoading, () => new JoinLoadingState(flow));
        states.Register(context, Game, () => new GameState(flow), new StateOptions { RequiresSession = true });
        states.Register(context, Disconnected, () => new DisconnectedState());
        return flow;
    }
}

/// <summary>The services the states of the valley share, and what they remember between two states.</summary>
internal sealed class ValleyFlow(IStateStack states, IWorldSessions sessions, IIntegratedServer server, INetwork network)
{
    public IStateStack States { get; } = states;

    public IWorldSessions Sessions { get; } = sessions;

    public IIntegratedServer Server { get; } = server;

    public INetwork Network { get; } = network;

    /// <summary>Gets or sets the address of the remote server to join.</summary>
    public string JoinAddress { get; set; } = string.Empty;

    /// <summary>Gets or sets why the last game ended, for the disconnected screen.</summary>
    public string? LastReason { get; set; }

    /// <summary>Gets the request to open the game to other players, if the host made one.</summary>
    public NetworkOpening? Opening { get; set; }

    /// <summary>Gets or sets the game state while it is in the stack.</summary>
    public GameState? Game { get; set; }

    /// <summary>Closes the connection, then shows why the game ended.</summary>
    public void Disconnect(string reason)
    {
        Network.Stop();
        LastReason = reason;
        States.Replace(ValleyStates.Disconnected);
    }
}

/// <summary>The initial state of the server: it opens the world, and stops the server when the world cannot open.</summary>
internal sealed class ServerState(IStateStack states, IWorldSessions sessions, IIntegratedServer server, INetwork network) : ApplicationState
{
    private WorldSession? _session;

    public override void Enter()
    {
        // A dedicated server listens on the network at once; an integrated server listens in memory, until its host opens it.
        if (!server.IsIntegratedServer)
        {
            network.Listen();
        }

        _session = sessions.Start();
    }

    public override void Update(in PhaseTime time)
    {
        if (_session!.Failure is not null)
        {
            // Stops the server; the client of an integrated server learns why from IntegratedServerLost.
            states.PopAll();
        }
    }
}

/// <summary>The main menu, where the player picks solo or a server to join.</summary>
internal sealed class MenuState : ApplicationState
{
}

/// <summary>The screen of the reason why a game ended.</summary>
internal sealed class DisconnectedState : ApplicationState
{
}

/// <summary>Starts the integrated server, connects to it, and enters the game once the world is loaded.</summary>
internal sealed class SoloLoadingState(ValleyFlow flow) : ApplicationState
{
    private WorldSession? _session;

    public override void Enter() => flow.Server.Start();

    public override void Update(in PhaseTime time)
    {
        if (flow.Server.UnexpectedStop is { } stop)
        {
            // The server failed to start, or its world could not open; the default action of IntegratedServerLost ended the session.
            flow.Disconnect(stop.Reason);
            return;
        }

        if (_session is null)
        {
            if (flow.Server.State == IntegratedServerState.Running)
            {
                // The server listens in memory as soon as it runs; its world may still load.
                flow.Network.Connect(MemoryTransportModule.DefaultAddress, MemoryTransportModule.TransportName);
                _session = flow.Sessions.Start();
            }

            return;
        }

        if (_session.Failure is { } failure)
        {
            // The connection failed: the server is of no use any more.
            flow.Server.Stop();
            flow.Disconnect(failure.Reason);
        }
        else if (_session.State == SessionState.Active)
        {
            flow.States.Replace(ValleyStates.Game);
        }
    }
}

/// <summary>Joins a remote server: no server context is created.</summary>
internal sealed class JoinLoadingState(ValleyFlow flow) : ApplicationState
{
    private WorldSession? _session;

    public override void Enter()
    {
        flow.Network.Connect(flow.JoinAddress);
        _session = flow.Sessions.Start();
    }

    public override void Update(in PhaseTime time)
    {
        if (_session!.Failure is { } failure)
        {
            // A refusal of the server names its reason, such as a version that differs.
            flow.Disconnect(failure.Reason);
        }
        else if (_session.State == SessionState.Active)
        {
            flow.States.Replace(ValleyStates.Game);
        }
    }
}

/// <summary>The game: it opens to other players, returns to the menu, and leaves when its server is lost.</summary>
internal sealed class GameState(ValleyFlow flow) : ApplicationState
{
    public override void Enter() => flow.Game = this;

    public override void Exit() => flow.Game = null;

    public override bool OnGlobalEvent(GlobalEvent e)
    {
        if (e is IntegratedServerLost lost)
        {
            // The server crashed: show why. Not handled, so that the default action ends the world session.
            flow.Disconnect(lost.Reason);
        }

        return false;
    }

    /// <summary>The player picks "Open to other players" in the pause menu.</summary>
    public void OpenToOthers() => flow.Opening = flow.Network.OpenToNetwork();

    /// <summary>The player picks "Back to the menu".</summary>
    public void ReturnToMenu()
    {
        flow.Sessions.End();
        flow.Server.Stop();
        flow.Network.Stop();
        flow.States.Replace(ValleyStates.Menu);
        flow.Opening = null;
    }
}
