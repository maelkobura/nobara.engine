// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Core.Resources;

namespace Nobara.World;

/// <summary>
/// A building made of templates that the generator places, larger than a chunk
/// or not: a <c>Structure</c> resource. <see cref="IStructures"/> finds where
/// they are.
/// </summary>
public sealed class Structure
{
    internal Structure(ResourceData resource, Schemas.Structure content, ImmutableArray<StructurePiece> pieces, int order)
    {
        (Resource, Content, Pieces, Order) = (resource, content, pieces, order);
        IsRotated = !content.Placement.HasRotate || content.Placement.Rotate;
    }

    /// <summary>Gets the object identifier: <c>structure:example.worlds.ruin</c>.</summary>
    public string ObjectId => Resource.ObjectId;

    /// <summary>Gets the resource, from which a module reads the free properties it declared.</summary>
    public ResourceData Resource { get; }

    /// <summary>Gets the edge, in blocks, of the squares of the world that have one structure at most.</summary>
    public int Spacing => Content.Placement.Spacing;

    /// <summary>Gets the blocks between the origins of two neighbors, at least.</summary>
    public int Separation => Content.Placement.Separation;

    /// <summary>Gets the priority: where two structures meet, the highest wins, then the first by identifier.</summary>
    public int Priority => Content.Priority;

    internal Schemas.Structure Content { get; }

    internal ImmutableArray<StructurePiece> Pieces { get; }

    /// <summary>Gets the place of the structure among all of them: the first ones win.</summary>
    internal int Order { get; }

    internal bool IsRotated { get; }

    /// <summary>Gets whether its height depends on the ground.</summary>
    internal bool NeedsGround => Content.HeightCase != Schemas.Structure.HeightOneofCase.Fixed;

    /// <summary>Gets how far a block may be from the origin along X or Z.</summary>
    internal int Reach { get; init; }

    /// <summary>Gets the biomes where it is, by <see cref="Biome.Index"/>.</summary>
    internal bool[] Biomes { get; init; } = [];

    /// <summary>Gets the tags that the resource names, with their members.</summary>
    internal ImmutableArray<(string Id, ImmutableArray<string> Members)> Tags { get; init; } = [];

    /// <summary>Tells whether the resource names a generator.</summary>
    internal bool IsEverywhereIn(Generator generator) => Content.Generator.Contains(generator.ObjectId);

    /// <summary>Tells whether a generator may place it.</summary>
    internal bool IsPlacedIn(Generator generator) => IsEverywhereIn(generator) || (generator.BiomeSelector is not null && generator.Biomes.Any(b => Biomes[b.Biome.Index]));

    /// <summary>
    /// Finds the variant of a structure that a save started: the same one, or,
    /// once the settings changed, the first one with the same file.
    /// </summary>
    internal StructureVariant? FindVariant(int piece, uint variant, string file) =>
        piece < Pieces.Length && variant < (uint)Pieces[piece].Variants.Length && string.Equals(Pieces[piece].Variants[(int)variant].Template.File, file, StringComparison.Ordinal)
            ? Pieces[piece].Variants[(int)variant]
            : Pieces.SelectMany(p => p.Variants).FirstOrDefault(v => string.Equals(v.Template.File, file, StringComparison.Ordinal));

    /// <summary>Returns the object identifier.</summary>
    /// <returns>The object identifier.</returns>
    public override string ToString() => ObjectId;
}

/// <summary>A piece of a structure: where it is, and the templates among which one is drawn.</summary>
internal sealed record StructurePiece(int X, int Y, int Z, int Turns, ImmutableArray<StructureVariant> Variants)
{
    /// <summary>Gets the chances of each variant.</summary>
    public ImmutableArray<float> Weights { get; } = [.. Variants.Select(v => v.Weight)];

    /// <summary>Gets the box that any variant stays in, from the origin of the structure before it turns.</summary>
    public BlockBox Box { get; } = new(
        X,
        Y,
        Z,
        X + Variants.Max(v => v.Template.SizeAfter(Turns).X) - 1,
        Y + Variants.Max(v => v.Template.SizeAfter(Turns).Y) - 1,
        Z + Variants.Max(v => v.Template.SizeAfter(Turns).Z) - 1);
}

/// <summary>A template that a piece may be, with the cells that code finishes.</summary>
internal sealed record StructureVariant(StructureTemplate Template, float Weight, ImmutableArray<Schemas.StructureMarker> Markers);
