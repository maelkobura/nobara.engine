// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Game;

/// <summary>
/// The service of game time: the tick number of the context, the levers on
/// the simulation (pause, time scale, tick rate), and the clocks of the
/// dimensions. Resolve it with <c>context.Resolve&lt;IGameTime&gt;()</c>;
/// there is one per context.
/// </summary>
/// <remarks>
/// <para>
/// Game time is raw: a count of ticks per dimension, on 64 bits. It knows no
/// day, night, or season; game modules build those on the clocks.
/// </para>
/// <para>
/// At the start of each tick, before the first stage, the clock of each
/// dimension that is not frozen goes up by one. During the first tick after
/// a clock is added at 0, it reads 1.
/// </para>
/// <para>
/// The levers belong to the context that has authority over game time. A
/// context has it unless a <see cref="GameTimeFollower"/> is held, taken with
/// <see cref="Follow"/> by the code that makes the context the client of a
/// server; the server then decides, and the levers refuse to change game
/// time. The changes of pause, scale, and rate take effect at the next frame. Use
/// the service on the loop thread of the context.
/// </para>
/// </remarks>
public interface IGameTime
{
    /// <summary>Gets the number of the tick that runs, or of the last tick that ran, from 1; 0 before the first tick.</summary>
    ulong Tick
    {
        [HotPath]
        get;
    }

    /// <summary>
    /// Gets the real time measured by the loop since the context started. It
    /// goes on during a pause and ignores the time scale.
    /// </summary>
    TimeSpan RealTime
    {
        [HotPath]
        get;
    }

    /// <summary>
    /// Gets or sets whether the simulation is paused: no tick runs, and no
    /// clock moves. Real time goes on. While a <see cref="GameTimeFollower"/>
    /// is held, setting it asks the server through
    /// <see cref="GameTimeFollower.PauseRequests"/> instead: the value changes
    /// when the follower applies the answer, and setting the value last
    /// asked does nothing. An exception of the handler, such as for a
    /// connection that just closed, reaches the caller.
    /// </summary>
    /// <exception cref="InvalidOperationException">On set: <see cref="HasAuthority"/> is <see langword="false"/> and the follower has no <see cref="GameTimeFollower.PauseRequests"/>; the message gives the reason of the follower. On set to <see langword="true"/>: <see cref="CanPause"/> is <see langword="false"/>; the message gives the reason of the first active block, or tells that the server does not allow it.</exception>
    /// <remarks>A change emits <see cref="GamePauseChanged"/> when the event bus is present.</remarks>
    bool Paused { get; set; }

    /// <summary>
    /// Gets whether the simulation may be paused: <see langword="false"/> while
    /// at least one <see cref="PauseBlock"/> taken with <see cref="BlockPause"/>
    /// is held, such as by a server open to the network, whose players cannot
    /// all be stopped, and while a <see cref="GameTimeFollower"/> is held
    /// unless the server allows a pause through
    /// <see cref="GameTimeFollower.SetCanPause"/>.
    /// </summary>
    bool CanPause { get; }

    /// <summary>
    /// Keeps the simulation from pausing until the returned block is disposed.
    /// When the simulation is paused, taking a block resumes it, as setting
    /// <see cref="Paused"/> to <see langword="false"/> does, and logs the reason.
    /// </summary>
    /// <param name="reason">Why the simulation must not pause, for the log and for the error of a refused pause.</param>
    /// <returns>The block; dispose it to release the hold.</returns>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="reason"/> is <see langword="null"/>.</exception>
    PauseBlock BlockPause(string reason);

    /// <summary>
    /// Gets whether the context has authority over game time:
    /// <see langword="true"/> unless a <see cref="GameTimeFollower"/> taken
    /// with <see cref="Follow"/> is held.
    /// </summary>
    bool HasAuthority { get; }

    /// <summary>
    /// Gives the authority over game time to a server until the returned
    /// follower is disposed. Meanwhile, the setters of <see cref="TimeScale"/>
    /// and <see cref="TickRate"/>, and the methods <see cref="Jump"/> and
    /// <see cref="SetFrozen"/>, throw; setting <see cref="Paused"/> throws
    /// too, unless the follower forwards it through
    /// <see cref="GameTimeFollower.PauseRequests"/>. The holder applies the
    /// state of the server through the follower.
    /// </summary>
    /// <param name="reason">Why the server has authority, for the error of a refused lever.</param>
    /// <returns>The follower; dispose it to take the authority back.</returns>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="reason"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A follower is already held.</exception>
    GameTimeFollower Follow(string reason);

    /// <summary>
    /// Gets or sets how many ticks run per second of real time, as a factor of
    /// the tick rate: 2 runs twice as many ticks. The duration of a tick does
    /// not change, so the simulation stays the same; only its speed does.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not greater than 0 and at most 100.</exception>
    /// <exception cref="InvalidOperationException">On set: <see cref="HasAuthority"/> is <see langword="false"/>.</exception>
    /// <remarks>
    /// A change emits <see cref="TimeScaleChanged"/> when the event bus is
    /// present. While a follower is held, it gives the scale of the server,
    /// without <see cref="GameTimeFollower.Cadence"/>.
    /// </remarks>
    double TimeScale { get; set; }

    /// <summary>Gets or sets the number of ticks per second at a time scale of 1. Changing it changes the duration of a tick.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not greater than 0 and at most 1000.</exception>
    /// <exception cref="InvalidOperationException">On set: <see cref="HasAuthority"/> is <see langword="false"/>.</exception>
    /// <remarks>A change emits <see cref="TickRateChanged"/> when the event bus is present.</remarks>
    double TickRate { get; set; }

    /// <summary>Gets the duration of one tick: the inverse of <see cref="TickRate"/>.</summary>
    TimeSpan TickDuration { get; }

    /// <summary>Gets the dimensions that have a clock, in the order of their identifiers.</summary>
    IReadOnlyList<DimensionId> Dimensions { get; }

    /// <summary>Tells whether a dimension has a clock.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <returns><see langword="true"/> when it has one.</returns>
    [HotPath]
    bool HasDimension(DimensionId dimension);

    /// <summary>Adds the clock of a dimension.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="clock">The value the clock starts at, such as a saved value.</param>
    /// <exception cref="ArgumentException">The dimension already has a clock.</exception>
    void AddDimension(DimensionId dimension, ulong clock = 0);

    /// <summary>Removes the clock of a dimension. The tasks scheduled on it are canceled.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <exception cref="ArgumentException">The dimension has no clock, or is <see cref="DimensionId.Default"/>, whose clock is never removed.</exception>
    void RemoveDimension(DimensionId dimension);

    /// <summary>Gets the clock of a dimension: the number of ticks of game time it has counted.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <returns>The clock.</returns>
    /// <exception cref="ArgumentException">The dimension has no clock.</exception>
    [HotPath]
    ulong GetClock(DimensionId dimension);

    /// <summary>
    /// Moves the clock of a dimension forward at once, without simulating the
    /// ticks between, such as to skip a night. The tasks that the jump leaves
    /// behind run at the next tick.
    /// </summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="ticks">How many ticks to skip; 0 does nothing.</param>
    /// <exception cref="ArgumentException">The dimension has no clock.</exception>
    /// <exception cref="OverflowException">The clock would go beyond 2^64 - 1.</exception>
    /// <exception cref="InvalidOperationException"><see cref="HasAuthority"/> is <see langword="false"/>.</exception>
    /// <remarks>A jump emits <see cref="DimensionClockJumped"/> when the event bus is present.</remarks>
    void Jump(DimensionId dimension, ulong ticks);

    /// <summary>
    /// Sets the clock of a dimension, such as to the value that a save holds.
    /// Unlike <see cref="Jump"/>, it may move the clock back, and it emits
    /// nothing: call it while a world loads, before anything of it runs. The
    /// tasks scheduled on the clock stay due at the same value.
    /// </summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="clock">The value.</param>
    /// <exception cref="ArgumentException">The dimension has no clock.</exception>
    /// <exception cref="InvalidOperationException"><see cref="HasAuthority"/> is <see langword="false"/>.</exception>
    void SetClock(DimensionId dimension, ulong clock);

    /// <summary>Tells whether the clock of a dimension is frozen.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <returns><see langword="true"/> when it is frozen.</returns>
    /// <exception cref="ArgumentException">The dimension has no clock.</exception>
    [HotPath]
    bool IsFrozen(DimensionId dimension);

    /// <summary>
    /// Freezes or releases the clock of a dimension. A frozen clock does not
    /// move, its tasks wait, and the systems that go through dimensions skip
    /// it. The tick number of the context still goes up.
    /// </summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="frozen">Whether the clock is frozen.</param>
    /// <exception cref="ArgumentException">The dimension has no clock.</exception>
    /// <exception cref="InvalidOperationException"><see cref="HasAuthority"/> is <see langword="false"/>.</exception>
    /// <remarks>A change emits <see cref="DimensionFreezeChanged"/> when the event bus is present.</remarks>
    void SetFrozen(DimensionId dimension, bool frozen);
}
