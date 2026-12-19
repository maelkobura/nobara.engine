// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;

namespace Nobara.Save;

/// <summary>The world open in the context, as <see cref="IWorldSaves.Current"/> gives it.</summary>
/// <param name="Name">The name of the world in the storage backend.</param>
/// <param name="Id">The UUID of the world, given when it was created.</param>
public sealed record SavedWorld(string Name, Guid Id);

/// <summary>How a save point ended, and what it wrote.</summary>
public sealed record SavePointResult
{
    /// <summary>Gets whether the point is committed: the world reopened from now on is the one of the point.</summary>
    public required bool Succeeded { get; init; }

    /// <summary>
    /// Gets why the storage refused the point, or
    /// <see cref="StorageFailure.None"/> when it succeeded or failed for a
    /// reason that <see cref="Message"/> gives.
    /// </summary>
    public StorageFailure Failure { get; init; }

    /// <summary>Gets what went wrong, for the log and for the player, or <see langword="null"/>.</summary>
    public string? Message { get; init; }

    /// <summary>Gets the tick of the context that the point captured: everything in the point is as it was at the end of this tick.</summary>
    public ulong Tick { get; init; }

    /// <summary>Gets how long the simulation was frozen for the capture.</summary>
    public TimeSpan FreezeDuration { get; init; }

    /// <summary>Gets how long the point took, from the start of the capture to the end of the commit.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>Gets the number of chunks captured, those of every grid included.</summary>
    public int Chunks { get; init; }

    /// <summary>Gets the number of grids captured, besides the terrains: those that moved, or that changed otherwise.</summary>
    public int Grids { get; init; }

    /// <summary>Gets the number of entities captured, those of players included.</summary>
    public int Entities { get; init; }

    /// <summary>Gets the number of players captured.</summary>
    public int Players { get; init; }

    /// <summary>Gets the number of sections of save participants captured.</summary>
    public int Sections { get; init; }

    /// <summary>Gets the number of bytes written, once compressed; 0 when nothing had changed, or when the point failed.</summary>
    public long BytesWritten { get; init; }
}

/// <summary>How a world is duplicated.</summary>
public sealed class DuplicateWorldOptions
{
    /// <summary>
    /// Gets whether the copy keeps the UUID of the world.
    /// <see langword="false"/> by default: the two worlds go separate ways,
    /// and a client that keeps a cache per world must not mix them.
    /// </summary>
    public bool KeepId { get; init; }
}

/// <summary>
/// The worlds that a server saves: a game module chooses the world that a
/// session opens, and decides when to save it. Resolve it with
/// <c>context.Resolve&lt;IWorldSaves&gt;()</c>.
/// </summary>
/// <remarks>
/// <para>
/// A context has one world open at a time, from the start of a world session
/// to its end (<see cref="IWorldSessions"/>). The world opens as a loading
/// task of the session, so that a world that cannot be opened cancels the
/// session, with the reason in <see cref="WorldSession.Failure"/>. Ending
/// the session closes the world, without saving it: what changed since the
/// last save point is lost, unless the game asks for a point first.
/// </para>
/// <para>
/// nSave never saves by itself, with one exception: when a dedicated server
/// is asked to stop from outside, it commits a last point before the world
/// closes, unless <c>save.saveOnStop</c> is false.
/// </para>
/// <para>
/// Use it on the loop thread of the context. The tasks it returns complete on
/// the loop thread; code that awaits them resumes at the next synchronization
/// point when it started with <see cref="ModuleContext.SynchronizationContext"/>
/// current, as callbacks posted by a module do.
/// </para>
/// </remarks>
public interface IWorldSaves
{
    /// <summary>Gets the open world, or <see langword="null"/>: without a session, while the world opens, or in a session that keeps no world.</summary>
    SavedWorld? Current { get; }

    /// <summary>Gets the number of ticks that the open world has run since it was created; 0 without one.</summary>
    ulong GameTime { get; }

    /// <summary>Gets whether a save point is requested or being written.</summary>
    bool IsSaving { get; }

    /// <summary>Gets the result of the last save point of the context, or <see langword="null"/> before the first one.</summary>
    SavePointResult? LastPoint { get; }

    /// <summary>Gets the number of bytes that the committed save points of the context have written.</summary>
    long BytesWritten { get; }

    /// <summary>
    /// Makes the next world session open a world that exists. Call it before
    /// <see cref="IWorldSessions.Start"/>; it replaces the choice made before,
    /// and holds for one session.
    /// </summary>
    /// <param name="name">The name of the world.</param>
    /// <exception cref="StorageException">The name is not a valid world name.</exception>
    /// <exception cref="InvalidOperationException">A session has started already.</exception>
    /// <remarks>The world is opened for this context only, after the backend recovered it from a crash if needed. When it cannot be opened, the session is canceled, and the exception of its failure is a <see cref="StorageException"/>.</remarks>
    void OpenInNextSession(string name);

    /// <summary>
    /// Makes the next world session create a world, with a new UUID, and open
    /// it. Call it before <see cref="IWorldSessions.Start"/>; it replaces the
    /// choice made before, and holds for one session.
    /// </summary>
    /// <param name="name">The name of the world.</param>
    /// <exception cref="StorageException">The name is not a valid world name.</exception>
    /// <exception cref="InvalidOperationException">A session has started already.</exception>
    /// <remarks>The world exists, empty, from the start of the session; its content is saved at the first save point. A name that is taken cancels the session (<see cref="StorageFailure.WorldExists"/>).</remarks>
    void CreateInNextSession(string name);

    /// <summary>
    /// Asks for a save point of the open world. Before the next tick, the
    /// simulation freezes while what changed since the last point is copied;
    /// it then goes on while the copy is written and committed in the
    /// background.
    /// </summary>
    /// <returns>
    /// How the point ended. The task never fails: read
    /// <see cref="SavePointResult.Succeeded"/>. It is canceled when the
    /// context stops before the point is captured.
    /// </returns>
    /// <remarks>
    /// Requests made while a point is written wait for its end, and are served
    /// together by one point. A paused simulation is saved too. A point requested before the
    /// session ends is committed before the world closes: the end waits for it.
    /// After a failure, the committed data is the one of the last point, and
    /// the next point writes everything that this one did not.
    /// </remarks>
    /// <exception cref="InvalidOperationException">No world is open.</exception>
    Task<SavePointResult> RequestPoint();

    /// <summary>
    /// Copies a world, as it was at its last save point, into a new world. The
    /// world may be the open one, for example to keep a copy after a point.
    /// </summary>
    /// <param name="source">The name of the world to copy.</param>
    /// <param name="target">The name of the new world.</param>
    /// <param name="options">Whether the copy keeps the UUID; the defaults when <see langword="null"/>.</param>
    /// <returns>A task that completes once the copy is committed, or fails with a <see cref="StorageException"/>; no world is then left under the name of the target.</returns>
    /// <remarks>It runs in the background, in turn with save points: a point requested during the copy waits for its end.</remarks>
    /// <exception cref="StorageException">A name is not a valid world name.</exception>
    Task Duplicate(string source, string target, DuplicateWorldOptions? options = null);
}
