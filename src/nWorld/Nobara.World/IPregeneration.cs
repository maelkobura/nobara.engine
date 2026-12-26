// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.World;

/// <summary>
/// Generates areas of a saved world before anyone goes there, by default while no player
/// is connected. It exists on the server only: a module that also runs on the
/// client resolves it with <c>context.TryResolve</c>.
/// </summary>
/// <remarks>
/// <para>
/// Use it on the loop thread of the context, during a session that keeps its
/// world. The chunks go through nVoxel and nSave like those of a player, so an
/// area visited later is the one that a visit would have made. The chunks that
/// the save holds are skipped without being loaded.
/// </para>
/// <para>
/// The areas are generated one after the other, in the order they were asked
/// for. With nNetwork, the first connection suspends them, and they go on once
/// the last one is closed, unless the
/// <see cref="Mode"/> lets them go on. nWorld asks nSave for a save point every
/// <see cref="ChunksPerPoint"/> chunks generated, and at the end of an area,
/// unless <see cref="PregenerationArea.RequestsSavePoints"/> is <see langword="false"/>.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// IPregeneration pregeneration = context.Resolve&lt;IPregeneration&gt;();
/// _spawn = pregeneration.Start(context, DimensionId.Default, new PregenerationArea { Radius = 64 });
/// // Later:
/// context.Logger.Info($"{_spawn.State}: {_spawn.Done} of {_spawn.Total} chunks.");
/// </code>
/// </example>
public interface IPregeneration
{
    /// <summary>The number of chunks generated between two save points: a crash loses no more, and the save cache does not grow with the area.</summary>
    const int ChunksPerPoint = 8192;

    /// <summary>The largest <see cref="PregenerationArea.Radius"/>, in chunks.</summary>
    const int MaxRadius = 32768;

    /// <summary>The number of chunks that cannot be generated from which an area is given up.</summary>
    const int MaxFailures = 64;

    /// <summary>Gets when the areas go on: what <see cref="SetMode"/> chose, or else <see cref="WorldSettings.Pregeneration"/>.</summary>
    PregenerationMode Mode { get; }

    /// <summary>Gets the areas that have not ended, in the order they are generated.</summary>
    IReadOnlyList<Pregeneration> Areas { get; }

    /// <summary>Asks for an area to be generated.</summary>
    /// <param name="owner">The module that asks. The area is canceled if the error policy turns it off.</param>
    /// <param name="dimension">A dimension with a generator.</param>
    /// <param name="area">The area.</param>
    /// <returns>The progress of the area; dispose it to cancel what remains.</returns>
    /// <exception cref="ArgumentException">The dimension has no generator that runs, or the area holds no chunk of its band or goes beyond the coordinates of blocks.</exception>
    /// <exception cref="InvalidOperationException">No saved world is open: the chunks would be lost.</exception>
    Pregeneration Start(ModuleContext owner, DimensionId dimension, PregenerationArea area);

    /// <summary>
    /// Chooses when the areas go on, for every module, until the end of the
    /// session: such as <see cref="PregenerationMode.WithPlayers"/> while every
    /// player is away. The areas keep their progress, and follow at the next
    /// tick.
    /// </summary>
    /// <param name="mode">The mode, or <see langword="null"/> to go back to the one of the server.</param>
    /// <returns>
    /// <see langword="false"/> when whoever runs the server does not let
    /// modules choose (<see cref="WorldSettings.ModulesManagePregeneration"/>):
    /// nothing changes then.
    /// </returns>
    bool SetMode(PregenerationMode? mode);
}

/// <summary>When areas are generated in advance.</summary>
public enum PregenerationMode
{
    /// <summary>Never: the areas wait.</summary>
    Off,

    /// <summary>While no player is connected.</summary>
    WithoutPlayers,

    /// <summary>All the time. The chunks around the players still come first.</summary>
    WithPlayers,
}

/// <summary>An area to generate: the chunks of a vertical cylinder, from its center outward.</summary>
public sealed class PregenerationArea
{
    /// <summary>Gets the coordinate of the center along X, in blocks.</summary>
    public int CenterX { get; init; }

    /// <summary>Gets the coordinate of the center along Z, in blocks.</summary>
    public int CenterZ { get; init; }

    /// <summary>Gets the horizontal radius, in chunks around the chunk of the center, as in <see cref="Voxel.ChunkArea"/>: 0 is one column.</summary>
    public required int Radius { get; init; }

    /// <summary>Gets the lowest height, in blocks; without it, or under the band of the generator, the bottom of the band.</summary>
    public int? MinY { get; init; }

    /// <summary>Gets the highest height, in blocks; without it, or above the band of the generator, the top of the band.</summary>
    public int? MaxY { get; init; }

    /// <summary>Gets the most chunks to generate for each second of simulated time, at least 1; without it, as many as the server can.</summary>
    public int? ChunksPerSecond { get; init; }

    /// <summary>
    /// Gets whether nWorld asks nSave for save points while the area is generated and at its end; <see langword="true"/>
    /// by default. Without them, the module asks for its own with nSave: until a point, the save cache grows
    /// with the area, and a crash loses the chunks generated.
    /// </summary>
    public bool RequestsSavePoints { get; init; } = true;
}

/// <summary>Where an area to generate is.</summary>
public enum PregenerationState
{
    /// <summary>It waits for the areas asked for before it.</summary>
    Waiting,

    /// <summary>Its chunks are being generated.</summary>
    Running,

    /// <summary>It waits for the players to leave, or for another <see cref="IPregeneration.Mode"/>.</summary>
    Suspended,

    /// <summary>Every chunk was gone through. <see cref="Pregeneration.Failed"/> counts those that could not be generated.</summary>
    Completed,

    /// <summary>It was disposed, or its session ended. The chunks already generated stay.</summary>
    Canceled,

    /// <summary>It was given up; <see cref="Pregeneration.Problem"/> says why.</summary>
    GivenUp,
}

/// <summary>An area being generated. Read it on the loop thread; dispose it to cancel what remains.</summary>
public sealed class Pregeneration : IDisposable
{
    internal Pregeneration(ModuleContext owner, GeneratedDimension target, PregenerationWalk walk, PregenerationArea area) =>
        (Owner, Target, Walk, ChunksPerSecond, RequestsSavePoints, Total) = (owner, target, walk, area.ChunksPerSecond, area.RequestsSavePoints, walk.Count);

    /// <summary>Gets the dimension.</summary>
    public DimensionId Dimension => Target.Generation.Dimension;

    /// <summary>Gets where it is.</summary>
    public PregenerationState State { get; internal set; }

    /// <summary>Gets whether it has ended, in any way.</summary>
    public bool HasEnded => State >= PregenerationState.Completed;

    /// <summary>Gets the number of chunks in the area.</summary>
    public long Total { get; }

    /// <summary>Gets the number of chunks gone through: <see cref="Generated"/>, <see cref="Skipped"/>, and <see cref="Failed"/>.</summary>
    public long Done => Generated + Skipped + Failed;

    /// <summary>Gets the number of chunks generated, those that were in memory and not in the save yet included.</summary>
    public long Generated { get; internal set; }

    /// <summary>Gets the number of chunks that the save held.</summary>
    public long Skipped { get; internal set; }

    /// <summary>Gets the number of chunks that could not be generated; the log says why.</summary>
    public long Failed { get; internal set; }

    /// <summary>Gets why it was given up, or <see langword="null"/>.</summary>
    public string? Problem { get; internal set; }

    internal ModuleContext Owner { get; }

    internal GeneratedDimension Target { get; }

    internal PregenerationWalk Walk { get; }

    internal int? ChunksPerSecond { get; }

    internal bool RequestsSavePoints { get; }

    /// <summary>Cancels what remains. The chunks already generated stay in the save. A second call does nothing.</summary>
    public void Dispose()
    {
        // Its tickets go at the next tick.
        if (!HasEnded) State = PregenerationState.Canceled;
    }
}
