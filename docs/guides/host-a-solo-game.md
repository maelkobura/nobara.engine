# Host a solo game

This guide takes the player of a fictional valley game from the main menu
into a solo game, opens the game to other players, and brings the player back
to the menu, or to a screen that tells why the game ended. A solo game runs
an integrated server: a server context in the process of the client, which
the client reaches through the memory transport, exactly as it would reach a
remote server. The code excerpts come from
`src/nNetwork/Nobara.Network.Tests/Samples/ValleyStates.cs`, which the tests
of nNetwork compile and run with a client and its integrated server.

Prerequisites:

- a distribution that loads nContext, nNetwork, and the extension
  `nobara.network.memorytransport` on both sides;
- a game module that depends on them, and declares its states in its
  `module.nobara`: the client states of the steps below, and one server
  state, the initial state of the server side;
- the states and world sessions of nContext, which [its module
  sheet](../../src/nContext/README.md) describes.

## 1. Open the world on the server

The same server state serves a dedicated server and an integrated server. It
opens the world as it enters, and stops the server when the world cannot
open:

```csharp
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
```

An integrated server needs no call to listen: the memory transport listens
for the client of its process as the server starts. When the world of an
integrated server cannot open, nContext passes the reason of the failed
session to the client.

## 2. Start the integrated server from a loading state

When the player picks "Solo" in the menu, the menu replaces itself with a
loading state. The loading state starts the integrated server, connects to it
once it runs, starts the world session of the client, and enters the game
once the world is loaded:

```csharp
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
```

`Start` returns at once: the modules of the server start on their own loop
thread, and `State` becomes `Running` a few frames later. The world session of
the client stays in `Starting` until the handshake is done and the world of
the server is open. `ValleyFlow` holds the services the states share, and
`Disconnect` stops the network and shows the disconnected screen with the
reason.

## 3. Join a remote server instead

Joining a remote server creates no server context: the loading state connects
and starts the session at once. A server that refuses the client, such as one
of another version, names its reason, which reaches the state through the
failure of its session:

```csharp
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
```

## 4. Open the game, return to the menu, and handle a crash

The game state does three more things:

```csharp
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
```

- **Open to other players.** `OpenToNetwork` asks the integrated server to
  listen with UDP, on `network.address` and `network.port`, without
  reloading its world. The request answers a few frames later:
  `NetworkOpening.Address` is the address to give to the other players, or
  `Failure` says why the server could not listen. From then on, the server
  no longer pauses, and a pause under way is lifted.
- **Back to the menu.** The client ends its session and stops the
  integrated server. The server receives a stop request: its world session
  ends first, where a module of the game asks for a last save point (see
  [Save a world from a game module](save-a-world-from-a-game-module.md)), then
  it stops. `IIntegratedServer.State` is `None` once it is gone, and the menu
  can start another game.
- **A crash.** When the integrated server stops on an error, fails to start,
  or stops by itself, nContext raises `IntegratedServerLost` with the reason.
  The game shows it on the disconnected screen. The process goes on.

When the player closes the game during a solo game, the client ends its
session and stops, and the core stops the integrated server first, through
the same stop request: the server still ends its world.

## What to read next

- [The nContext module sheet](../../src/nContext/README.md#integrated-server):
  the states of an integrated server, and what nContext does when it stops.
- [The nNetwork module sheet](../../src/nNetwork/README.md#opening-to-the-network):
  the opening to the network, and the memory transport.
