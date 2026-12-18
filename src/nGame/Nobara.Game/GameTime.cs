// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Loop;

namespace Nobara.Game;

/// <summary>The clock of one dimension, and the tasks scheduled on it.</summary>
internal sealed class DimensionClock(DimensionId id, ulong tick)
{
    public DimensionId Id { get; } = id;

    public ulong Tick { get; set; } = tick;

    public bool Frozen { get; set; }

    public TaskHeap Tasks { get; } = new();
}

/// <summary>Game time of one context, over the levers of the core on the tick.</summary>
internal sealed class GameTime : IGameTime
{
    // The highest time scale of the tick control of the core.
    private const double MaxTimeScale = 100;

    private readonly TickControl _control;
    private readonly List<DimensionClock> _clocks = [];
    private readonly List<DimensionId> _ids = [];
    private readonly List<PauseBlock> _pauseBlocks = [];
    private readonly Logger _logger;
    private GameTimeFollower? _follower;
    private FollowState _followed;

    public GameTime(TickControl control, Logger logger)
    {
        _control = control;
        _logger = logger;
        AddDimension(DimensionId.Default);
    }

    /// <summary>Gets or sets where the levers send their notifications; <see langword="null"/> without the event bus.</summary>
    public IGameNotifications? Notifications { get; set; }

    /// <summary>Gets what to do with the tasks of a removed dimension.</summary>
    public Action<DimensionClock>? Removed { get; set; }

    public ulong Tick { get; private set; }

    public TimeSpan RealTime { get; private set; }

    public bool Paused
    {
        get => _control.Paused;
        set
        {
            if (_follower is not null)
            {
                RequestPaused(_follower, value);
                return;
            }

            if (value && value != _control.Paused && !CanPause)
            {
                throw new InvalidOperationException($"The simulation cannot pause: {_pauseBlocks[0].Reason}");
            }

            ApplyPaused(value);
        }
    }

    public bool HasAuthority => _follower is null;

    public GameTimeFollower Follow(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (_follower is not null)
        {
            throw new InvalidOperationException($"Game time already follows: {_follower.HeldReason}");
        }

        _followed = new FollowState(_control.Paused, _control.TimeScale, _control.TickRate);
        _follower = new GameTimeFollower(this, reason);
        return _follower;
    }

    public bool CanPause => _pauseBlocks.Count == 0 && (_follower is null || _followed.ServerCanPause);

    public PauseBlock BlockPause(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var block = new PauseBlock(this, reason);
        _pauseBlocks.Add(block);
        if (_control.Paused)
        {
            _logger.Info($"The simulation resumes and can no longer pause: {reason}");
            ApplyPaused(false);
        }

        return block;
    }

    /// <summary>Releases a block taken with <see cref="BlockPause"/>.</summary>
    internal void Release(PauseBlock block) => _pauseBlocks.Remove(block);

    public double TimeScale
    {
        get => _follower is null ? _control.TimeScale : _followed.ServerTimeScale;
        set
        {
            RequireAuthority();
            double previous = _control.TimeScale;
            _control.TimeScale = value;
            if (previous != value)
            {
                Notifications?.TimeScaleChanged(previous, value);
            }
        }
    }

    public double TickRate
    {
        get => _control.TickRate;
        set
        {
            RequireAuthority();
            ApplyTickRate(value);
        }
    }

    public TimeSpan TickDuration => _control.TickDuration;

    public IReadOnlyList<DimensionId> Dimensions => _ids;

    /// <summary>Gets the clocks, in the order of their dimensions.</summary>
    public List<DimensionClock> Clocks
    {
        [HotPath]
        get => _clocks;
    }

    public bool HasDimension(DimensionId dimension) => Find(dimension) >= 0;

    public void AddDimension(DimensionId dimension, ulong clock = 0)
    {
        int index = Find(dimension);
        if (index >= 0)
        {
            throw new ArgumentException($"The {dimension} already has a clock.", nameof(dimension));
        }

        _clocks.Insert(~index, new DimensionClock(dimension, clock));
        _ids.Insert(~index, dimension);
    }

    public void RemoveDimension(DimensionId dimension)
    {
        if (dimension == DimensionId.Default)
        {
            throw new ArgumentException("The clock of the default dimension is never removed.", nameof(dimension));
        }

        int index = Require(dimension);
        DimensionClock clock = _clocks[index];
        _clocks.RemoveAt(index);
        _ids.RemoveAt(index);
        Removed?.Invoke(clock);
    }

    public ulong GetClock(DimensionId dimension) => _clocks[Require(dimension)].Tick;

    public void Jump(DimensionId dimension, ulong ticks)
    {
        RequireAuthority();
        ApplyJump(dimension, ticks);
    }

    public bool IsFrozen(DimensionId dimension) => _clocks[Require(dimension)].Frozen;

    public void SetFrozen(DimensionId dimension, bool frozen)
    {
        RequireAuthority();
        ApplyFrozen(dimension, frozen);
    }

    /// <summary>Gets the time scale the tick control runs at: the scale of the server times the cadence while a follower exists.</summary>
    internal double EffectiveTimeScale => _control.TimeScale;

    /// <summary>Applies the pause of the server, without the check of pause blocks.</summary>
    internal void FollowPaused(bool paused)
    {
        // The answer of the server is the state now; a request sent after it is still on its way and comes later.
        _followed.RequestedPaused = null;
        ApplyPaused(paused);
    }

    /// <summary>Applies whether the server allows the context to ask for a pause.</summary>
    internal void FollowCanPause(bool canPause) => _followed.ServerCanPause = canPause;

    /// <summary>Applies the time scale of the server, times the cadence.</summary>
    internal void FollowTimeScale(double scale)
    {
        if (!(scale > 0 && scale <= MaxTimeScale))
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, $"The time scale is greater than 0 and at most {MaxTimeScale}; pause the tick to stop it.");
        }

        double previous = _followed.ServerTimeScale;
        _followed.ServerTimeScale = scale;
        ApplyEffectiveTimeScale();
        if (previous != scale)
        {
            Notifications?.TimeScaleChanged(previous, scale);
        }
    }

    /// <summary>Applies the tick rate of the server.</summary>
    internal void FollowTickRate(double rate) => ApplyTickRate(rate);

    /// <summary>Gets the cadence of the follower.</summary>
    internal double Cadence => _followed.Cadence;

    /// <summary>Sets the cadence of the follower, without an event.</summary>
    internal void SetCadence(double cadence)
    {
        if (!(cadence >= GameTimeFollower.MinCadence && cadence <= GameTimeFollower.MaxCadence))
        {
            throw new ArgumentOutOfRangeException(nameof(cadence), cadence, $"The cadence is between {GameTimeFollower.MinCadence} and {GameTimeFollower.MaxCadence}.");
        }

        _followed.Cadence = cadence;
        ApplyEffectiveTimeScale();
    }

    public void SetClock(DimensionId dimension, ulong clock)
    {
        RequireAuthority();
        FollowClock(dimension, clock);
    }

    /// <summary>Sets the clock of a dimension without an event; it may go back.</summary>
    internal void FollowClock(DimensionId dimension, ulong tick) => _clocks[Require(dimension)].Tick = tick;

    /// <summary>Applies a jump of the server.</summary>
    internal void FollowJump(DimensionId dimension, ulong ticks) => ApplyJump(dimension, ticks);

    /// <summary>Applies a freeze of the server, and remembers the clocks the follower froze.</summary>
    internal void FollowFrozen(DimensionId dimension, bool frozen)
    {
        if (ApplyFrozen(dimension, frozen))
        {
            if (frozen)
            {
                _followed.Frozen.Add(dimension);
            }
            else
            {
                _followed.Frozen.Remove(dimension);
            }
        }
    }

    /// <summary>Ends a follower: gives back the authority and the state the context had when it was taken.</summary>
    internal void Unfollow(GameTimeFollower follower)
    {
        if (_follower != follower)
        {
            return;
        }

        FollowState followed = _followed;
        _follower = null;
        _followed = default;

        double previousScale = followed.ServerTimeScale;
        _control.TimeScale = followed.TimeScale;
        if (previousScale != followed.TimeScale)
        {
            Notifications?.TimeScaleChanged(previousScale, followed.TimeScale);
        }

        ApplyTickRate(followed.TickRate);
        ApplyPaused(followed.Paused && CanPause);
        foreach (DimensionId dimension in followed.Frozen)
        {
            if (Find(dimension) >= 0)
            {
                ApplyFrozen(dimension, false);
            }
        }
    }

    // Passes a change of pause asked while following to the handler of the follower; the state changes when the server answers.
    private void RequestPaused(GameTimeFollower follower, bool paused)
    {
        Action<bool>? requests = follower.HeldPauseRequests;
        if (requests is null)
        {
            RequireAuthority();
        }

        // Compared with the last request still on its way, so that a resume asked right after a pause is not lost.
        if (paused == (_followed.RequestedPaused ?? _control.Paused))
        {
            return;
        }

        if (paused && !CanPause)
        {
            string reason = _pauseBlocks.Count > 0 ? _pauseBlocks[0].Reason : "the server does not allow it";
            throw new InvalidOperationException($"The simulation cannot pause: {reason}");
        }

        requests!(paused);
        _followed.RequestedPaused = paused;
    }

    private void RequireAuthority()
    {
        if (_follower is not null)
        {
            throw new InvalidOperationException($"The server has authority over game time: {_follower.HeldReason}");
        }
    }

    private void ApplyPaused(bool paused)
    {
        if (paused != _control.Paused)
        {
            _control.Paused = paused;
            Notifications?.PauseChanged(paused);
        }
    }

    private void ApplyTickRate(double rate)
    {
        double previous = _control.TickRate;
        _control.TickRate = rate;
        if (previous != rate)
        {
            Notifications?.TickRateChanged(previous, rate);
        }
    }

    private void ApplyEffectiveTimeScale() =>
        _control.TimeScale = Math.Min(_followed.ServerTimeScale * _followed.Cadence, MaxTimeScale);

    private void ApplyJump(DimensionId dimension, ulong ticks)
    {
        DimensionClock clock = _clocks[Require(dimension)];
        if (ticks == 0)
        {
            return;
        }

        ulong from = clock.Tick;
        clock.Tick = checked(from + ticks);
        Notifications?.ClockJumped(dimension, from, clock.Tick);
    }

    // Freezes or releases a clock; tells whether it changed.
    private bool ApplyFrozen(DimensionId dimension, bool frozen)
    {
        DimensionClock clock = _clocks[Require(dimension)];
        if (clock.Frozen == frozen)
        {
            return false;
        }

        clock.Frozen = frozen;
        Notifications?.FreezeChanged(dimension, frozen);
        return true;
    }

    /// <summary>Starts a tick: records its number and moves the clocks that are not frozen.</summary>
    [HotPath]
    public void BeginTick(ulong tick)
    {
        Tick = tick;
        foreach (DimensionClock clock in _clocks)
        {
            if (!clock.Frozen)
            {
                clock.Tick++;
            }
        }
    }

    /// <summary>Adds the real time of a frame.</summary>
    [HotPath]
    public void AddRealTime(TimeSpan elapsed) => RealTime += elapsed;

    /// <summary>Finds the clock of a dimension.</summary>
    /// <returns>The index of the clock, or the complement of where it would go.</returns>
    [HotPath]
    public int Find(DimensionId dimension)
    {
        int low = 0;
        int high = _clocks.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) >> 1;
            DimensionId id = _clocks[middle].Id;
            if (id == dimension)
            {
                return middle;
            }

            if (id < dimension)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return ~low;
    }

    [HotPath]
    private int Require(DimensionId dimension)
    {
        int index = Find(dimension);
        return index >= 0 ? index : throw new ArgumentException($"The {dimension} has no clock.", nameof(dimension));
    }
}

/// <summary>The state a context had when a follower was taken, and the state the follower applies.</summary>
internal struct FollowState(bool paused, double timeScale, double tickRate)
{
    public readonly bool Paused = paused;

    public readonly double TimeScale = timeScale;

    public readonly double TickRate = tickRate;

    public double ServerTimeScale = timeScale;

    public double Cadence = 1;

    public bool ServerCanPause;

    /// <summary>The pause last asked of the server, until an answer of the server applies; <see langword="null"/> when none is on its way.</summary>
    public bool? RequestedPaused;

    public readonly List<DimensionId> Frozen = [];
}
