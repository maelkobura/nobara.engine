// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Game;

/// <summary>
/// The hold of a context that follows the game time of a server, taken with
/// <see cref="IGameTime.Follow"/>. While it is held,
/// <see cref="IGameTime.HasAuthority"/> is <see langword="false"/>, the levers
/// of <see cref="IGameTime"/> refuse to change game time, and the holder
/// applies the state of the server through this object. Dispose it to give
/// the authority back.
/// </summary>
/// <remarks>Use it on the loop thread of the context, as <see cref="IGameTime"/>.</remarks>
public sealed class GameTimeFollower : IDisposable
{
    /// <summary>The lowest <see cref="Cadence"/>.</summary>
    public const double MinCadence = 0.5;

    /// <summary>The highest <see cref="Cadence"/>.</summary>
    public const double MaxCadence = 2;

    private readonly string _reason;
    private GameTime? _owner;
    private Action<bool>? _pauseRequests;

    internal GameTimeFollower(GameTime owner, string reason)
    {
        _owner = owner;
        _reason = reason;
    }

    /// <summary>Gets why the context follows the game time of a server, as given when the follower was taken.</summary>
    /// <exception cref="ObjectDisposedException">The follower is disposed.</exception>
    public string Reason
    {
        get
        {
            _ = Owner;
            return _reason;
        }
    }

    /// <summary>Gets the reason without the check of disposal, for the messages of the levers.</summary>
    internal string HeldReason => _reason;

    /// <summary>
    /// Gets or sets a factor of speed applied on top of the time scale of the
    /// server, to catch up with the server or to wait for it. The tick runs
    /// at the scale of the server times the cadence, capped at 100;
    /// <see cref="IGameTime.TimeScale"/> still gives the scale of the server.
    /// It starts at 1, and a change emits no event.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">On set: the value is not between <see cref="MinCadence"/> and <see cref="MaxCadence"/>.</exception>
    /// <exception cref="ObjectDisposedException">The follower is disposed.</exception>
    public double Cadence
    {
        get => Owner.Cadence;
        set => Owner.SetCadence(value);
    }

    /// <summary>
    /// Gets or sets what receives the pauses asked through
    /// <see cref="IGameTime.Paused"/> while the follower is held, such as code
    /// that forwards them to the server. <see cref="IGameTime.Paused"/> does
    /// not change at once: it changes when the answer of the server is applied
    /// with <see cref="SetPaused"/>. <see langword="null"/>, the default,
    /// refuses them: setting <see cref="IGameTime.Paused"/> throws.
    /// </summary>
    /// <remarks>
    /// The handler receives <see langword="true"/> to ask for a pause and
    /// <see langword="false"/> to ask for a resume. It is not called when the
    /// value asked is the one last asked, or the state when no request waits
    /// for its answer, nor for a pause while
    /// <see cref="IGameTime.CanPause"/> is <see langword="false"/>. An
    /// exception it throws reaches the code that set
    /// <see cref="IGameTime.Paused"/>.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The follower is disposed.</exception>
    public Action<bool>? PauseRequests
    {
        get
        {
            _ = Owner;
            return _pauseRequests;
        }

        set
        {
            _ = Owner;
            _pauseRequests = value;
        }
    }

    /// <summary>Gets the handler of pause requests without the check of disposal, for the levers.</summary>
    internal Action<bool>? HeldPauseRequests => _pauseRequests;

    private GameTime Owner => _owner ?? throw new ObjectDisposedException(nameof(GameTimeFollower));

    /// <summary>
    /// Applies the pause of the server, even while a <see cref="PauseBlock"/>
    /// is held: the server decides.
    /// </summary>
    /// <param name="paused">Whether the server is paused.</param>
    /// <exception cref="ObjectDisposedException">The follower is disposed.</exception>
    /// <remarks>A change emits <see cref="GamePauseChanged"/> when the event bus is present.</remarks>
    public void SetPaused(bool paused) => Owner.FollowPaused(paused);

    /// <summary>
    /// Applies whether the server allows the context to pause:
    /// <see cref="IGameTime.CanPause"/> is <see langword="true"/> only when it
    /// does and no <see cref="PauseBlock"/> is held locally. It is
    /// <see langword="false"/> when the follower is taken, and forgotten when
    /// it is disposed. A change emits no event.
    /// </summary>
    /// <param name="canPause">Whether the server allows a pause.</param>
    /// <exception cref="ObjectDisposedException">The follower is disposed.</exception>
    public void SetCanPause(bool canPause) => Owner.FollowCanPause(canPause);

    /// <summary>Applies the time scale of the server; the tick runs at that scale times <see cref="Cadence"/>.</summary>
    /// <param name="scale">The time scale of the server.</param>
    /// <exception cref="ArgumentOutOfRangeException">The value is not greater than 0 and at most 100.</exception>
    /// <exception cref="ObjectDisposedException">The follower is disposed.</exception>
    /// <remarks>A change emits <see cref="TimeScaleChanged"/> when the event bus is present.</remarks>
    public void SetTimeScale(double scale) => Owner.FollowTimeScale(scale);

    /// <summary>Applies the tick rate of the server.</summary>
    /// <param name="rate">The number of ticks per second of the server at a time scale of 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">The value is not greater than 0 and at most 1000.</exception>
    /// <exception cref="ObjectDisposedException">The follower is disposed.</exception>
    /// <remarks>A change emits <see cref="TickRateChanged"/> when the event bus is present.</remarks>
    public void SetTickRate(double rate) => Owner.FollowTickRate(rate);

    /// <summary>
    /// Sets the clock of a dimension to the value of the server, as a silent
    /// correction: no event, and the clock may go back. The tasks the new
    /// value leaves behind run at the next tick.
    /// </summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="tick">The clock of the server.</param>
    /// <exception cref="ArgumentException">The dimension has no clock.</exception>
    /// <exception cref="ObjectDisposedException">The follower is disposed.</exception>
    public void SetClock(DimensionId dimension, ulong tick) => Owner.FollowClock(dimension, tick);

    /// <summary>Applies a jump of the server, as <see cref="IGameTime.Jump"/> does.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="ticks">How many ticks to skip; 0 does nothing.</param>
    /// <exception cref="ArgumentException">The dimension has no clock.</exception>
    /// <exception cref="OverflowException">The clock would go beyond 2^64 - 1.</exception>
    /// <exception cref="ObjectDisposedException">The follower is disposed.</exception>
    /// <remarks>A jump emits <see cref="DimensionClockJumped"/> when the event bus is present.</remarks>
    public void Jump(DimensionId dimension, ulong ticks) => Owner.FollowJump(dimension, ticks);

    /// <summary>
    /// Applies a freeze of the server, as <see cref="IGameTime.SetFrozen"/>
    /// does. Disposing the follower releases the clocks it froze.
    /// </summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="frozen">Whether the clock is frozen.</param>
    /// <exception cref="ArgumentException">The dimension has no clock.</exception>
    /// <exception cref="ObjectDisposedException">The follower is disposed.</exception>
    /// <remarks>A change emits <see cref="DimensionFreezeChanged"/> when the event bus is present.</remarks>
    public void SetFrozen(DimensionId dimension, bool frozen) => Owner.FollowFrozen(dimension, frozen);

    /// <summary>
    /// Gives the authority over game time back to the context. The pause, the
    /// time scale, and the tick rate return to what they were when the
    /// follower was taken, with their events; the pause stays off while a
    /// <see cref="PauseBlock"/> is held. The clocks the follower froze are
    /// released; the others keep their state. Disposing it again does nothing.
    /// </summary>
    public void Dispose()
    {
        GameTime? owner = _owner;
        if (owner is not null)
        {
            _owner = null;
            owner.Unfollow(this);
        }
    }
}
