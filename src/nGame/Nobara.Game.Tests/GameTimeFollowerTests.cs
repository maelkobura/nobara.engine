// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Event;
using Nobara.Game.Tests.Support;

namespace Nobara.Game.Tests;

/// <summary>Authority over game time: the follower of a server, the levers it refuses, and the state it applies.</summary>
public sealed class GameTimeFollowerTests : IDisposable
{
    private const string Reason = "The context is the client of a connection.";

    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(10);

    private readonly GameHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    // Starts a game whose single system counts the ticks, and returns its game time.
    private (Engine Engine, IGameTime Time, Func<int> Ticks) Counting()
    {
        IGameTime? time = null;
        int ticks = 0;
        _harness.Module("example.farm", m => m.OnInitialize = p =>
        {
            time = p.Time;
            p.Schedule.AddSystem(p.Context, "example.farm.count", TickStages.Entities, new CountSystem(() => ticks++));
        });
        Engine engine = _harness.Start();
        return (engine, time!, () => ticks);
    }

    // Starts a game with the event bus, and returns its game time and the events of the levers.
    private (Engine Engine, IGameTime Time, List<string> Events) Recording()
    {
        _harness.WithEvents = true;
        var events = new List<string>();
        IGameTime? time = null;
        _harness.Module("example.farm", m => m.OnInitialize = p =>
        {
            time = p.Time;
            IEventBus bus = p.Context.Resolve<IEventBus>();
            bus.Subscribe(p.Context, (ref GamePauseChanged e) => events.Add($"pause {e.Paused}"));
            bus.Subscribe(p.Context, (ref TimeScaleChanged e) => events.Add($"scale {e.Previous} {e.Current}"));
            bus.Subscribe(p.Context, (ref TickRateChanged e) => events.Add($"rate {e.Previous} {e.Current}"));
            bus.Subscribe(p.Context, (ref DimensionClockJumped e) => events.Add($"jump {e.Dimension} {e.From} {e.To}"));
            bus.Subscribe(p.Context, (ref DimensionFreezeChanged e) => events.Add($"freeze {e.Dimension} {e.Frozen}"));
        });
        Engine engine = _harness.Start();
        return (engine, time!, events);
    }

    [Fact]
    public void While_a_follower_is_held_the_levers_are_refused_with_its_reason()
    {
        (Engine engine, IGameTime time, _) = Counting();
        using (engine)
        {
            Assert.True(time.HasAuthority);
            GameTimeFollower follower = time.Follow(Reason);
            Assert.False(time.HasAuthority);
            Assert.Equal(Reason, follower.Reason);

            Action[] levers =
            [
                () => time.Paused = true,
                () => time.Paused = false,
                () => time.TimeScale = 2,
                () => time.TickRate = 20,
                () => time.Jump(DimensionId.Default, 10),
                () => time.SetFrozen(DimensionId.Default, true),
            ];
            foreach (Action lever in levers)
            {
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(lever);
                Assert.Contains("server has authority over game time", error.Message);
                Assert.Contains(Reason, error.Message);
            }

            Assert.False(time.Paused);
            Assert.Equal(1, time.TimeScale);
            Assert.Equal(30, time.TickRate);
            Assert.Equal(0UL, time.GetClock(DimensionId.Default));
            Assert.False(time.IsFrozen(DimensionId.Default));
        }
    }

    [Fact]
    public void While_a_follower_is_held_dimensions_pause_blocks_and_clocks_stay_allowed()
    {
        (Engine engine, IGameTime time, _) = Counting();
        using (engine)
        {
            using GameTimeFollower follower = time.Follow(Reason);
            var cave = new DimensionId(2);

            time.AddDimension(cave, clock: 40);
            Assert.Equal(40UL, time.GetClock(cave));
            using (time.BlockPause("The server listens on the network."))
            {
                Assert.False(time.CanPause);
            }

            time.RemoveDimension(cave);
            Assert.False(time.HasDimension(cave));
        }
    }

    [Fact]
    public void Once_the_follower_is_disposed_the_levers_are_allowed_again()
    {
        (Engine engine, IGameTime time, _) = Counting();
        using (engine)
        {
            time.Follow(Reason).Dispose();

            Assert.True(time.HasAuthority);
            time.Paused = true;
            time.TimeScale = 2;
            time.TickRate = 20;
            time.Jump(DimensionId.Default, 10);
            time.SetFrozen(DimensionId.Default, true);

            Assert.True(time.Paused);
            Assert.Equal(2, time.TimeScale);
            Assert.Equal(20, time.TickRate);
            Assert.Equal(10UL, time.GetClock(DimensionId.Default));
            Assert.True(time.IsFrozen(DimensionId.Default));
        }
    }

    [Fact]
    public void Only_one_follower_is_held_at_a_time()
    {
        (Engine engine, IGameTime time, _) = Counting();
        using (engine)
        {
            GameTimeFollower first = time.Follow(Reason);
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => time.Follow("Another server."));
            Assert.Contains(Reason, error.Message);

            first.Dispose();
            using GameTimeFollower second = time.Follow("Another server.");
            Assert.False(time.HasAuthority);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_follower_needs_a_reason(string reason)
    {
        (Engine engine, IGameTime time, _) = Counting();
        using (engine)
        {
            Assert.Throws<ArgumentException>(() => time.Follow(reason));
            Assert.Throws<ArgumentNullException>(() => time.Follow(null!));
            Assert.True(time.HasAuthority);
        }
    }

    [Fact]
    public void The_follower_applies_the_state_of_the_server_with_the_events_of_the_levers()
    {
        (Engine engine, IGameTime time, List<string> events) = Recording();
        using (engine)
        {
            using PauseBlock block = time.BlockPause("The server listens on the network.");
            using GameTimeFollower follower = time.Follow(Reason);

            follower.SetPaused(true);
            follower.SetPaused(true);
            follower.SetPaused(false);
            follower.SetTimeScale(2);
            follower.SetTickRate(20);
            follower.Jump(DimensionId.Default, 100);
            follower.Jump(DimensionId.Default, 0);
            follower.SetFrozen(DimensionId.Default, true);
            follower.SetFrozen(DimensionId.Default, true);

            Assert.Equal(
                ["pause True", "pause False", "scale 1 2", "rate 30 20", "jump dimension 0 0 100", "freeze dimension 0 True"],
                events);
            Assert.Equal(2, time.TimeScale);
            Assert.Equal(20, time.TickRate);
            Assert.True(time.IsFrozen(DimensionId.Default));
        }
    }

    [Fact]
    public void The_follower_checks_the_values_of_the_server()
    {
        (Engine engine, IGameTime time, _) = Counting();
        using (engine)
        {
            using GameTimeFollower follower = time.Follow(Reason);

            Assert.Throws<ArgumentOutOfRangeException>(() => follower.SetTimeScale(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => follower.SetTimeScale(101));
            Assert.Throws<ArgumentOutOfRangeException>(() => follower.SetTickRate(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => follower.SetTickRate(1001));
            Assert.Throws<ArgumentException>(() => follower.SetClock(new DimensionId(2), 5));
            Assert.Equal(1, time.TimeScale);
            Assert.Equal(30, time.TickRate);
        }
    }

    [Fact]
    public void The_cadence_multiplies_the_scale_of_the_server_on_the_tick()
    {
        (Engine engine, IGameTime time, Func<int> ticks) = Counting();
        using (engine)
        {
            using GameTimeFollower follower = time.Follow(Reason);
            Assert.Equal(1, follower.Cadence);

            follower.SetTimeScale(2);
            follower.Cadence = 1.5;
            _harness.Run(engine, TimeSpan.FromSeconds(2), Frame);

            // 30 ticks per second, at 2 x 1.5.
            Assert.Equal(180, ticks());
            Assert.Equal(2, time.TimeScale);
            Assert.Equal(3, ((GameTime)time).EffectiveTimeScale);

            follower.Cadence = 0.5;
            Assert.Equal(1, ((GameTime)time).EffectiveTimeScale);
        }
    }

    [Fact]
    public void The_cadence_is_bounded_emits_no_event_and_the_tick_is_capped_at_100()
    {
        (Engine engine, IGameTime time, List<string> events) = Recording();
        using (engine)
        {
            using GameTimeFollower follower = time.Follow(Reason);

            Assert.Throws<ArgumentOutOfRangeException>(() => follower.Cadence = 0.49);
            Assert.Throws<ArgumentOutOfRangeException>(() => follower.Cadence = 2.01);
            Assert.Throws<ArgumentOutOfRangeException>(() => follower.Cadence = double.NaN);
            Assert.Equal(1, follower.Cadence);

            follower.Cadence = 2;
            Assert.Empty(events);

            follower.SetTimeScale(80);
            Assert.Equal(80, time.TimeScale);
            Assert.Equal(100, ((GameTime)time).EffectiveTimeScale);
            Assert.Equal(["scale 1 80"], events);
        }
    }

    [Fact]
    public void Setting_a_clock_is_silent_and_may_go_back()
    {
        (Engine engine, IGameTime time, List<string> events) = Recording();
        using (engine)
        {
            using GameTimeFollower follower = time.Follow(Reason);
            follower.SetClock(DimensionId.Default, 500);
            Assert.Equal(500UL, time.GetClock(DimensionId.Default));

            follower.SetClock(DimensionId.Default, 120);
            Assert.Equal(120UL, time.GetClock(DimensionId.Default));
            Assert.Empty(events);
        }
    }

    [Fact]
    public void Disposing_the_follower_restores_the_state_of_the_context_with_events()
    {
        (Engine engine, IGameTime time, List<string> events) = Recording();
        using (engine)
        {
            var cave = new DimensionId(2);
            var mine = new DimensionId(3);
            time.AddDimension(cave);
            time.AddDimension(mine);
            time.SetFrozen(cave, true);
            time.TimeScale = 3;
            events.Clear();

            GameTimeFollower follower = time.Follow(Reason);
            follower.SetPaused(true);
            follower.SetTimeScale(2);
            follower.Cadence = 1.5;
            follower.SetTickRate(20);
            follower.SetFrozen(cave, true);
            follower.SetFrozen(mine, true);
            events.Clear();

            follower.Dispose();

            Assert.True(time.HasAuthority);
            Assert.False(time.Paused);
            Assert.Equal(3, time.TimeScale);
            Assert.Equal(3, ((GameTime)time).EffectiveTimeScale);
            Assert.Equal(30, time.TickRate);
            Assert.True(time.IsFrozen(cave));
            Assert.False(time.IsFrozen(mine));
            Assert.Equal(["scale 2 3", "rate 20 30", "pause False", "freeze dimension 3 False"], events);

            // A second dispose does nothing more.
            events.Clear();
            follower.Dispose();
            Assert.Empty(events);
        }
    }

    [Fact]
    public void A_disposed_follower_refuses_every_member()
    {
        (Engine engine, IGameTime time, _) = Counting();
        using (engine)
        {
            GameTimeFollower follower = time.Follow(Reason);
            follower.Dispose();

            Assert.Throws<ObjectDisposedException>(() => follower.Reason);
            Assert.Throws<ObjectDisposedException>(() => follower.Cadence);
            Assert.Throws<ObjectDisposedException>(() => follower.Cadence = 1);
            Assert.Throws<ObjectDisposedException>(() => follower.SetPaused(true));
            Assert.Throws<ObjectDisposedException>(() => follower.SetCanPause(true));
            Assert.Throws<ObjectDisposedException>(() => follower.PauseRequests);
            Assert.Throws<ObjectDisposedException>(() => follower.PauseRequests = null);
            Assert.Throws<ObjectDisposedException>(() => follower.SetTimeScale(2));
            Assert.Throws<ObjectDisposedException>(() => follower.SetTickRate(20));
            Assert.Throws<ObjectDisposedException>(() => follower.SetClock(DimensionId.Default, 5));
            Assert.Throws<ObjectDisposedException>(() => follower.Jump(DimensionId.Default, 5));
            Assert.Throws<ObjectDisposedException>(() => follower.SetFrozen(DimensionId.Default, true));
            Assert.False(time.Paused);
        }
    }

    [Fact]
    public void A_pause_asked_while_following_goes_to_the_handler_without_changing_the_state()
    {
        (Engine engine, IGameTime time, List<string> events) = Recording();
        using (engine)
        {
            using GameTimeFollower follower = time.Follow(Reason);
            var requests = new List<bool>();
            follower.PauseRequests = requests.Add;
            follower.SetCanPause(true);

            time.Paused = true;
            Assert.Equal([true], requests);
            Assert.False(time.Paused);
            Assert.Empty(events);

            // The answer of the server changes the state.
            follower.SetPaused(true);
            Assert.True(time.Paused);
            Assert.Equal(["pause True"], events);

            // Asking for the current state does nothing.
            time.Paused = true;
            Assert.Equal([true], requests);
        }
    }

    [Fact]
    public void A_resume_asked_while_following_goes_to_the_handler()
    {
        (Engine engine, IGameTime time, _) = Counting();
        using (engine)
        {
            using GameTimeFollower follower = time.Follow(Reason);
            var requests = new List<bool>();
            follower.PauseRequests = requests.Add;
            follower.SetPaused(true);

            // A resume is asked even when the server does not allow a pause.
            time.Paused = false;
            Assert.Equal([false], requests);
            Assert.True(time.Paused);

            // Asking to pause again, against the resume on its way, needs the server to allow it.
            Assert.Throws<InvalidOperationException>(() => time.Paused = true);
            Assert.Equal([false], requests);
        }
    }

    [Fact]
    public void A_resume_asked_right_after_a_pause_is_not_lost()
    {
        (Engine engine, IGameTime time, _) = Counting();
        using (engine)
        {
            using GameTimeFollower follower = time.Follow(Reason);
            var requests = new List<bool>();
            follower.PauseRequests = requests.Add;
            follower.SetCanPause(true);

            // Both before the server answers: the resume goes too, though the state is still running.
            time.Paused = true;
            time.Paused = false;
            Assert.Equal([true, false], requests);
            Assert.False(time.Paused);

            // Asking the same again while it is on its way sends nothing more.
            time.Paused = false;
            Assert.Equal([true, false], requests);

            // The answers of the server arrive in turn; once applied, the state is the reference again.
            follower.SetPaused(true);
            follower.SetPaused(false);
            time.Paused = false;
            Assert.Equal([true, false], requests);
        }
    }

    [Fact]
    public void Without_a_handler_a_pause_asked_while_following_is_refused_with_the_reason_of_the_follower()
    {
        (Engine engine, IGameTime time, _) = Counting();
        using (engine)
        {
            using GameTimeFollower follower = time.Follow(Reason);
            follower.SetCanPause(true);
            Assert.Null(follower.PauseRequests);

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => time.Paused = true);
            Assert.Contains("server has authority over game time", error.Message);
            Assert.Contains(Reason, error.Message);
            Assert.False(time.Paused);
        }
    }

    [Fact]
    public void A_pause_the_server_does_not_allow_is_refused_before_the_handler()
    {
        (Engine engine, IGameTime time, _) = Counting();
        using (engine)
        {
            using GameTimeFollower follower = time.Follow(Reason);
            var requests = new List<bool>();
            follower.PauseRequests = requests.Add;

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => time.Paused = true);
            Assert.Equal("The simulation cannot pause: the server does not allow it", error.Message);

            follower.SetCanPause(true);
            using (time.BlockPause("The server listens on the network."))
            {
                error = Assert.Throws<InvalidOperationException>(() => time.Paused = true);
                Assert.Equal("The simulation cannot pause: The server listens on the network.", error.Message);
            }

            Assert.Empty(requests);
            Assert.False(time.Paused);
        }
    }

    [Fact]
    public void Can_pause_follows_the_server_and_the_local_blocks_and_is_forgotten_with_the_follower()
    {
        (Engine engine, IGameTime time, List<string> events) = Recording();
        using (engine)
        {
            Assert.True(time.CanPause);
            GameTimeFollower follower = time.Follow(Reason);
            Assert.False(time.CanPause);

            follower.SetCanPause(true);
            Assert.True(time.CanPause);
            using (time.BlockPause("The server listens on the network."))
            {
                Assert.False(time.CanPause);
            }

            Assert.True(time.CanPause);
            follower.SetCanPause(false);
            Assert.False(time.CanPause);
            Assert.Empty(events);

            follower.Dispose();
            Assert.True(time.CanPause);

            // A new follower starts with no pause allowed.
            using GameTimeFollower next = time.Follow(Reason);
            Assert.False(time.CanPause);
        }
    }

    private sealed class CountSystem(Action count) : ITickSystem
    {
        public void Run(in TickTime time) => count();
    }
}
