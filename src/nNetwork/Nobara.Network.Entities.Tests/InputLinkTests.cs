// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities.Tests.Support;

namespace Nobara.Network.Entities.Tests;

/// <summary>The inputs of the players, carried in a component of the entity each one controls.</summary>
public sealed class InputLinkTests : IDisposable
{
    private readonly Dictionary<TestGame, ComponentType<Steer>> _steer = [];
    private readonly Dictionary<TestGame, SteerRules> _rules = [];

    public InputLinkTests()
    {
        TestGame.Setup = game =>
        {
            ComponentType<Steer> steer = game.Worlds.RegisterComponent<Steer>(game.Context, "example.game.steer");
            InputType<Steer> type = game.Network.Inputs.Declare<Steer>("example.game.steer");
            var rules = new SteerRules();
            game.Entities.LinkInputs(game.Context, type, steer, rules);
            _steer[game] = steer;
            _rules[game] = rules;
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
    public void The_component_of_the_owned_entity_holds_the_input_as_the_server_reads_it()
    {
        using var session = ReplicationSession.Start();
        ReplicationEngine owner = session.Clients[0];
        EntityId farmer = session.Spawn(ReplicationEngine.FarmerId, default(WorldPosition), session.ConnectionOf(owner));
        session.Server.Game.Players.Bind(session.PlayerOf(owner), DimensionId.Default, farmer);
        EntityId mine = default;
        session.PumpUntil(() => session.TryGetOnClient(owner, farmer, out mine));

        // 0.3 is not a multiple of 1/256: the wire rounds it, and the client keeps the rounded input, as its prediction needs.
        owner.World.Add(mine, _steer[owner.Game], new Steer { Turn = 1, Aim = 0.3f });
        session.Frames(10);
        float sent = owner.World.Read(mine, _steer[owner.Game]).Aim;
        Assert.NotEqual(0.3f, sent);
        Assert.Equal(0.3f, sent, 1f / 512);
        Assert.Equal(sent, session.Server.World.Read(farmer, _steer[session.Server.Game]).Aim);
    }

    [Fact]
    public void A_client_replays_the_input_it_submitted_for_a_tick_with_the_one_before()
    {
        using var session = ReplicationSession.Start(clients: 1);
        ReplicationEngine owner = session.Clients[0];
        EntityId farmer = session.Spawn(ReplicationEngine.FarmerId, default(WorldPosition), session.ConnectionOf(owner));
        session.Server.Game.Players.Bind(session.PlayerOf(owner), DimensionId.Default, farmer);
        EntityId mine = default;
        session.PumpUntil(() => session.TryGetOnClient(owner, farmer, out mine) && owner.Network.Inputs.IsSynchronized);
        ComponentType<Steer> steer = _steer[owner.Game];
        owner.World.Add(mine, steer, default);
        var ticks = new ulong[5];
        for (int i = 0; i < ticks.Length; i++)
        {
            owner.World.Set(mine, steer, new Steer { Turn = 100 + i });
            session.Frame();
            ticks[i] = owner.Network.Inputs.Tick;
        }

        owner.World.Set(mine, steer, new Steer { Turn = -1 });
        SteerRules rules = _rules[owner.Game];
        var time = new TickTime(7, TimeSpan.FromSeconds(1.0 / 30));

        Assert.True(owner.Entities.ReplayInput(owner.World, mine, ticks[2], time));

        Assert.Equal(102, owner.World.Read(mine, steer).Turn);   // the input of that tick is back in the component
        (Steer input, Steer previous, ulong tick) = Assert.Single(rules.Applied);
        Assert.Equal(102, input.Turn);
        Assert.Equal(101, previous.Turn);
        Assert.Equal(7UL, tick);

        // A tick never submitted replays nothing; a server replays nothing.
        Assert.False(owner.Entities.ReplayInput(owner.World, mine, ticks[^1] + 10, time));
        Assert.False(session.Server.Entities.ReplayInput(session.Server.World, farmer, ticks[2], time));
        Assert.Single(rules.Applied);
    }

    [Fact]
    public void An_exception_of_the_rules_is_charged_to_the_module_that_linked_the_inputs()
    {
        using var session = ReplicationSession.Start(clients: 1);
        ReplicationEngine owner = session.Clients[0];
        EntityId farmer = session.Spawn(ReplicationEngine.FarmerId, default(WorldPosition), session.ConnectionOf(owner));
        session.Server.Game.Players.Bind(session.PlayerOf(owner), DimensionId.Default, farmer);
        EntityId mine = default;
        session.PumpUntil(() => session.TryGetOnClient(owner, farmer, out mine) && owner.Network.Inputs.IsSynchronized);
        owner.World.Add(mine, _steer[owner.Game], new Steer { Turn = 5 });
        session.Frame();
        _rules[owner.Game].Throws = true;

        // The policy of the tests stops the engine at the first fault, and names the module that linked the inputs.
        EngineStopException stop = Assert.Throws<EngineStopException>(() => owner.Entities.ReplayInput(owner.World, mine, owner.Network.Inputs.Tick, new TickTime(1, TimeSpan.FromSeconds(1.0 / 30))));

        Assert.Contains($"'{ReplicationEngine.GameId}'", stop.Message, StringComparison.Ordinal);
        Assert.Equal("The rules failed.", stop.InnerException?.Message);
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

/// <summary>Rules of the tests: they record what they are given.</summary>
internal sealed class SteerRules : IInputRules<Steer>
{
    public List<(Steer Input, Steer Previous, ulong Tick)> Applied { get; } = [];

    public bool Throws { get; set; }

    public void Apply(EntityWorld world, EntityId entity, in Steer input, in Steer previous, in TickTime time)
    {
        if (Throws)
        {
            throw new InvalidOperationException("The rules failed.");
        }

        Applied.Add((input, previous, time.Tick));
    }
}

/// <summary>An input of the tests, which the controller of the player writes into a component.</summary>
[NetSerializable]
internal partial struct Steer
{
    public int Turn;

    [NetQuantize(-1, 1, 1f / 256)]
    public float Aim;
}
