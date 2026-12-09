// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

/// <summary>The inputs of the players, carried in a component of the entity each one controls.</summary>
public sealed class InputLinkTests : IDisposable
{
    private readonly Dictionary<TestGame, ComponentType<Steer>> _steer = [];

    public InputLinkTests()
    {
        TestGame.Setup = game =>
        {
            ComponentType<Steer> steer = game.Worlds.RegisterComponent<Steer>(game.Context, "example.game.steer");
            InputType<Steer> type = game.Network.Inputs.Declare<Steer>("example.game.steer");
            game.Entities.LinkInputs(game.Context, type, steer);
            _steer[game] = steer;
        };
    }

    [Fact]
    public void The_component_of_the_owned_entity_reaches_the_entity_of_the_player_on_the_server()
    {
        using var session = ReplicationSession.Start(clients: 2);
        ReplicationEngine owner = session.Clients[0];
        ReplicationEngine other = session.Clients[1];
        EntityId farmer = session.Spawn(ReplicationEngine.FarmerId, default(WorldPosition), session.ConnectionOf(owner));
        session.Server.Game.Players.Bind(session.PlayerOf(owner), DimensionId.Default, farmer);
        EntityId mine = default;
        EntityId theirs = default;
        session.PumpUntil(() => session.TryGetOnClient(owner, farmer, out mine) && session.TryGetOnClient(other, farmer, out theirs));

        // The controller of the player writes the component of the entity it owns.
        owner.World.Add(mine, _steer[owner.Game], new Steer { Turn = 42 });
        session.Frames(10);
        Assert.Equal(42, session.Server.World.Read(farmer, _steer[session.Server.Game]).Turn);

        // A client that does not own the entity sends nothing for it.
        other.World.Add(theirs, _steer[other.Game], new Steer { Turn = -7 });
        owner.World.Set(mine, _steer[owner.Game], new Steer { Turn = 43 });
        session.Frames(10);
        Assert.Equal(43, session.Server.World.Read(farmer, _steer[session.Server.Game]).Turn);
        Assert.Equal(0, session.Server.Network.Inputs.GetStatistics(session.ConnectionOf(other)).Received);
    }

    [Fact]
    public void A_context_links_its_inputs_once()
    {
        Exception? second = null;
        TestGame.Setup = game =>
        {
            ComponentType<Steer> steer = game.Worlds.RegisterComponent<Steer>(game.Context, "example.game.steer");
            InputType<Steer> type = game.Network.Inputs.Declare<Steer>("example.game.steer");
            game.Entities.LinkInputs(game.Context, type, steer);
            second ??= Record.Exception(() => game.Entities.LinkInputs(game.Context, type, steer));
        };
        using var session = ReplicationSession.Start(clients: 0);

        Assert.IsType<InvalidOperationException>(second);
    }

    public void Dispose() => TestGame.Setup = null;
}

/// <summary>An input of the tests, which the controller of the player writes into a component.</summary>
[NetSerializable]
internal partial struct Steer
{
    public int Turn;
}
