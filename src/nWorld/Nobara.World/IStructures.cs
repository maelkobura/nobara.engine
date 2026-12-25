// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// The structures of the worlds, on a server: where they are, without
/// generating a chunk, and the markers that the game finishes, such as the
/// chests to fill. Resolve it with <see cref="ModuleContext.Resolve{T}"/>.
/// </summary>
/// <remarks>It belongs to the loop thread.</remarks>
public interface IStructures
{
    /// <summary>The largest radius of a search, in blocks.</summary>
    const int MaxSearchRadius = 32_768;

    /// <summary>The largest radius of a search, in squares of <see cref="Structure.Spacing"/>: it bounds the work for a structure that is nowhere.</summary>
    const int MaxSearchSquares = 128;

    /// <summary>Gets every structure, in the order in which they win over each other. They are read when nWorld starts.</summary>
    IReadOnlyList<Structure> Structures { get; }

    /// <summary>Gets a structure of the world at a block: one with a piece whose box holds it, whether its chunks are generated or not.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="block">The block.</param>
    /// <param name="structure">Receives the structure.</param>
    /// <returns><see langword="false"/> when there is none, or when the dimension is not generated in the session.</returns>
    bool TryGetAt(DimensionId dimension, BlockCoordinate block, [NotNullWhen(true)] out StructureLocation? structure);

    /// <summary>Gets the structures with a piece in a box of the world, whether its chunks are generated or not.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="min">The lowest corner.</param>
    /// <param name="max">The highest corner, included.</param>
    /// <returns>The structures, in the same order each time; none when the dimension is not generated in the session.</returns>
    /// <remarks>Each square of <see cref="Structure.Spacing"/> that is asked for the first time costs the height of the ground at one place: ask for an area around a player, not for a world.</remarks>
    IReadOnlyList<StructureLocation> FindIn(DimensionId dimension, BlockCoordinate min, BlockCoordinate max);

    /// <summary>
    /// Finds the structure whose origin is the closest, horizontally, in a
    /// job and without generating a chunk. Of two as close, it is the one with
    /// the lowest Z, then the lowest X.
    /// </summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="structureId">The object identifier of the structure.</param>
    /// <param name="from">Where the search starts.</param>
    /// <param name="radius">How far it goes, in blocks, from 0 to <see cref="MaxSearchRadius"/>, and to <see cref="MaxSearchSquares"/> times the spacing of the structure.</param>
    /// <param name="cancellation">Stops the search.</param>
    /// <returns>A task, which completes out of the loop thread: the structure, or <see langword="null"/> when none is that close or when the dimension is not generated in the session. It is canceled when the session ends.</returns>
    /// <exception cref="ArgumentException">No structure has the identifier.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="radius"/> is out of range.</exception>
    Task<StructureLocation?> FindNearestAsync(DimensionId dimension, string structureId, BlockCoordinate from, int radius, CancellationToken cancellation = default);

    /// <summary>
    /// Calls a handler for each marker of a name, on the loop thread, in the
    /// tick when its chunk enters the world for the first time. A chunk read
    /// from a save does not call it again: what the handler changes in the
    /// chunk is saved with it.
    /// </summary>
    /// <param name="module">The module of the handler, to which an exception is reported.</param>
    /// <param name="name">The name of the marker, as the <c>Structure</c> resources write it.</param>
    /// <param name="handler">The handler.</param>
    /// <returns>The subscription.</returns>
    /// <remarks>The handler may read and write the chunks (<see cref="IVoxelWorlds.ChunkAccess"/>), such as their block data. It submits what else it changes for later, such as a batch of blocks or an entity to create: after a crash between a save point and that work, the chunk is saved without it, and the marker is not handled again.</remarks>
    StructureMarkerSubscription SubscribeMarker(ModuleContext module, string name, Action<StructureMarker> handler);

    /// <summary>Makes a template of the blocks of a terrain and of their data, for a tool that writes <c>.nbst</c> files.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="first">A corner.</param>
    /// <param name="second">The opposite corner. Both are included.</param>
    /// <param name="unchanged">The object identifier of the block whose cells leave the world as it is when the template is placed, or <see langword="null"/>: every cell then replaces what is there, air included.</param>
    /// <returns>The file, or what is wrong.</returns>
    /// <exception cref="ArgumentException">The dimension has no terrain.</exception>
    /// <remarks>It reads the whole box at once: call it from a tool, not during play. In a tick system, declare that <see cref="IVoxelWorlds.ChunkAccess"/> is read.</remarks>
    StructureExport Export(DimensionId dimension, BlockCoordinate first, BlockCoordinate second, string? unchanged = null);
}

/// <summary>A structure at its place in the world.</summary>
public sealed class StructureLocation
{
    internal StructureLocation(StructurePlan plan) => Plan = plan;

    /// <summary>Gets the structure.</summary>
    public Structure Structure => Plan.Structure;

    /// <summary>Gets the origin.</summary>
    public BlockCoordinate Origin => Plan.Origin;

    /// <summary>Gets the clockwise quarter turns of the whole, from 0 to 3.</summary>
    public int Turns => Plan.Turns;

    /// <summary>Gets the lowest corner of the box around its pieces.</summary>
    public BlockCoordinate Min => new((int)Plan.Box.MinX, (int)Plan.Box.MinY, (int)Plan.Box.MinZ);

    /// <summary>Gets the highest corner of the box around its pieces, included.</summary>
    public BlockCoordinate Max => new((int)Plan.Box.MaxX, (int)Plan.Box.MaxY, (int)Plan.Box.MaxZ);

    /// <summary>Gets a seed of its own, the same each time the world is generated.</summary>
    public GenerationSeed Seed => Plan.Seed;

    /// <summary>Gets its pieces, in the order of the resource.</summary>
    public ImmutableArray<StructurePieceLocation> Pieces => [.. Plan.Pieces.Select(p => new StructurePieceLocation(p.File, p.Corner, new BlockCoordinate((int)p.Box.MaxX, (int)p.Box.MaxY, (int)p.Box.MaxZ), p.Turns))];

    internal StructurePlan Plan { get; }
}

/// <summary>A piece of a structure at its place in the world.</summary>
/// <param name="Template">The file of the template that was drawn, as the resource names it.</param>
/// <param name="Min">The lowest corner.</param>
/// <param name="Max">The highest corner, included.</param>
/// <param name="Turns">Its clockwise quarter turns, those of the structure included, from 0 to 3.</param>
public readonly record struct StructurePieceLocation(string Template, BlockCoordinate Min, BlockCoordinate Max, int Turns);

/// <summary>A marker of a structure whose chunk was just generated.</summary>
public sealed class StructureMarker
{
    internal StructureMarker(string name, Grid terrain, BlockCoordinate block, uint state, int turns, GenerationSeed seed, StructureLocation structure) =>
        (Name, Terrain, Block, State, Turns, Seed, Structure) = (name, terrain, block, state, turns, seed, structure);

    /// <summary>Gets the name.</summary>
    public string Name { get; }

    /// <summary>Gets the terrain of the dimension.</summary>
    public Grid Terrain { get; }

    /// <summary>Gets the block.</summary>
    public BlockCoordinate Block { get; }

    /// <summary>Gets the index of its state, the one that the template places. Where the template leaves the world as it is, any.</summary>
    public uint State { get; }

    /// <summary>Gets the clockwise quarter turns of its template, from 0 to 3.</summary>
    public int Turns { get; }

    /// <summary>Gets a seed of its own, the same each time the world is generated: draw from it what the marker becomes.</summary>
    public GenerationSeed Seed { get; }

    /// <summary>Gets the structure.</summary>
    public StructureLocation Structure { get; }
}

/// <summary>A handler of markers (<see cref="IStructures.SubscribeMarker"/>).</summary>
public sealed class StructureMarkerSubscription : IDisposable
{
    internal StructureMarkerSubscription(ModuleContext module, string name, Action<StructureMarker> handler) => (Module, Name, Handler) = (module, name, handler);

    /// <summary>Gets whether the handler is still called.</summary>
    public bool IsActive { get; private set; } = true;

    internal ModuleContext Module { get; }

    internal string Name { get; }

    internal Action<StructureMarker> Handler { get; }

    /// <summary>Stops the handler. A second call does nothing.</summary>
    public void Dispose() => IsActive = false;
}
