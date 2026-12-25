// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// How far a feature may place blocks around its origin, whatever its draws.
/// Each chunk looks for the features that start this far from it.
/// </summary>
/// <param name="Horizontal">The largest distance along X and along Z, in blocks.</param>
/// <param name="Up">The largest distance above the origin, in blocks.</param>
/// <param name="Down">The largest distance under the origin, in blocks.</param>
public readonly record struct FeatureExtent(int Horizontal, int Up, int Down)
{
    /// <summary>The largest distance in each direction, in blocks.</summary>
    public const int Max = 32;

    internal bool IsValid => Horizontal is >= 0 and <= Max && Up is >= 0 and <= Max && Down is >= 0 and <= Max;
}

/// <summary>What a feature places: a tree, a vein, or the shape that a module writes.</summary>
/// <remarks>
/// <para>
/// Every chunk that the feature may cross calls <see cref="Build"/> with the
/// same draws, checks the whole shape, and keeps the blocks that it holds.
/// The shape must therefore depend on the draws only. It is shared by several
/// threads: it keeps no state that it changes.
/// </para>
/// <para>
/// A tighter <see cref="Extent"/> costs less: up to 16 blocks horizontally,
/// or 8 for a shape that <see cref="IsWhole"/>, a chunk only needs those that
/// touch it.
/// </para>
/// </remarks>
[DeterministicGeneration]
public interface IFeatureShape
{
    /// <summary>Gets how far from its origin the shape may place blocks. A block placed farther makes the generation of the chunk fail.</summary>
    FeatureExtent Extent { get; }

    /// <summary>
    /// Gets whether no block that the shape needs may be lost to another
    /// feature. It is required to place a block that occupies several cells.
    /// Such a feature wins over the others; of two whose extents overlap, the
    /// second one is not placed at all.
    /// </summary>
    bool IsWhole => false;

    /// <summary>Places the blocks of one feature.</summary>
    /// <param name="canvas">Receives the blocks, by their offset from the origin.</param>
    /// <param name="random">The draws of this feature.</param>
    [HotPath]
    void Build(ref FeatureCanvas canvas, ref DerivedRandom random);
}

/// <summary>A cell of a block, by its offset from the origin of the block.</summary>
/// <param name="X">The offset along X.</param>
/// <param name="Y">The offset along Y.</param>
/// <param name="Z">The offset along Z.</param>
/// <param name="State">The index of the state that the cell holds.</param>
public readonly record struct FeatureCell(int X, int Y, int Z, uint State);

/// <summary>What the shape of a feature is created with.</summary>
public sealed class FeatureShapeContext
{
    private readonly IMultiBlockRegistry _multiBlocks;

    internal FeatureShapeContext(ResourceData resource, IFeatureSettings? settings, IBlockRegistry blocks, IMultiBlockRegistry multiBlocks) =>
        (Resource, Settings, Blocks, _multiBlocks) = (resource, settings, blocks, multiBlocks);

    /// <summary>Gets the resource of the feature.</summary>
    public ResourceData Resource { get; }

    /// <summary>Gets the settings that the type of feature adds, or <see langword="null"/> when no resource gives them.</summary>
    public IFeatureSettings? Settings { get; }

    /// <summary>Gets the blocks.</summary>
    public IBlockRegistry Blocks { get; }

    /// <summary>Gets every cell of a block, turned as its state says, the origin first.</summary>
    /// <param name="state">The index of the state.</param>
    /// <returns>The cells; a single one for an ordinary block.</returns>
    public ImmutableArray<FeatureCell> GetCells(uint state)
    {
        if (!_multiBlocks.IsMultiBlock(state)) return [new FeatureCell(0, 0, 0, state)];
        StateProperty part = Blocks.TypeOf(state).GetProperty("part");
        return [.. _multiBlocks.GetFootprint(Blocks.With(state, part, 0)).Select((c, i) => new FeatureCell(c.X, c.Y, c.Z, Blocks.With(state, part, i)))];
    }
}

/// <summary>
/// Something that generation places many times, such as a tree or a vein of
/// ore: a <c>Feature</c> resource, with its overrides.
/// </summary>
/// <remarks>Instances are immutable, whatever is reloaded in development mode, and any thread reads them.</remarks>
public sealed class Feature
{
    private readonly FeatureTypeRegistration? _registration;

    internal Feature(ResourceData resource, Schemas.Feature content, FeatureTypeRegistration? registration, IFeatureSettings? settings, IFeatureShape shape)
    {
        Resource = resource;
        Content = content;
        _registration = registration;
        Settings = settings;
        Shape = shape;
        Extent = shape.Extent;
    }

    /// <summary>Gets the object identifier: <c>feature:example.worlds.oak</c>.</summary>
    public string ObjectId => Resource.ObjectId;

    /// <summary>Gets the resource, from which a module reads the free properties it declared.</summary>
    public ResourceData Resource { get; }

    /// <summary>Gets the settings that its type adds, or <see langword="null"/>.</summary>
    public IFeatureSettings? Settings { get; }

    /// <summary>Gets how far it may place blocks around its origin.</summary>
    public FeatureExtent Extent { get; }

    /// <summary>Gets the priority: where two features meet, the highest wins, then the first by identifier.</summary>
    public int Priority => Content.Priority;

    /// <summary>Gets whether it can be placed: <see langword="false"/> once its type is withdrawn, or the module of its type is off.</summary>
    public bool IsAvailable => _registration is null or { IsActive: true };

    internal Schemas.Feature Content { get; }

    internal IFeatureShape Shape { get; }

    /// <summary>Gets the module of its type, or <see langword="null"/> for a type of nWorld.</summary>
    internal ModuleContext? Module => _registration?.Module;

    internal bool IsOnSurface => Content.Placement.Place == Schemas.FeaturePlace.Surface;

    /// <summary>Gets whether each state may be under the feature, or <see langword="null"/> when it needs nothing there.</summary>
    internal bool[]? Support { get; init; }

    /// <summary>Gets whether the feature may take the place of each state.</summary>
    internal bool[] Replace { get; init; } = [];

    /// <summary>Gets the biomes where it grows, by <see cref="Biome.Index"/>.</summary>
    internal bool[] Biomes { get; init; } = [];

    /// <summary>Gets the tags that the resource names, with their members: they decide what is placed as much as the resource.</summary>
    internal ImmutableArray<(string Id, ImmutableArray<string> Members)> Tags { get; init; } = [];

    /// <summary>Tells whether a generator may place it.</summary>
    internal bool GrowsIn(Generator generator) => GrowsEverywhereIn(generator) || generator.Biomes.Any(b => Biomes[b.Biome.Index]);

    /// <summary>Tells whether the resource names a generator.</summary>
    internal bool GrowsEverywhereIn(Generator generator) => Content.Generator.Contains(generator.ObjectId);

    /// <summary>Returns the object identifier.</summary>
    /// <returns>The object identifier.</returns>
    public override string ToString() => ObjectId;
}
