// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>
/// Tells where the ground is at any place without generating it, for the
/// structures: a generator gives it to <see cref="StageList.AddStructures"/>.
/// Several jobs call it at the same time.
/// </summary>
[DeterministicGeneration]
public interface IGroundHeight
{
    /// <summary>Gets the height of the highest block of the ground in a column of blocks, as the stages make it.</summary>
    /// <param name="x">The coordinate along X, in blocks.</param>
    /// <param name="z">The coordinate along Z, in blocks.</param>
    /// <returns>The height.</returns>
    int GetHeight(int x, int z);
}

/// <summary>A piece of a structure in the world.</summary>
/// <param name="Variant">What it is, or <see langword="null"/> for one that the resource lost since the structure was started.</param>
/// <param name="File">The file of its template.</param>
/// <param name="Box">Where it is.</param>
/// <param name="Turns">Its quarter turns, those of the structure included.</param>
internal sealed record PlannedPiece(StructureVariant? Variant, string File, BlockBox Box, int Turns)
{
    /// <summary>Gets the place of the variant in the piece of the resource, for the save.</summary>
    public int VariantIndex { get; init; }

    /// <summary>Gets the lowest corner.</summary>
    public BlockCoordinate Corner
    {
        [HotPath]
        get => new((int)Box.MinX, (int)Box.MinY, (int)Box.MinZ);
    }
}

/// <summary>A structure in the world, decided before any of its chunks is generated.</summary>
internal sealed class StructurePlan
{
    public StructurePlan(Structure structure, BlockCoordinate origin, int turns, GenerationSeed seed, ImmutableArray<PlannedPiece> pieces)
    {
        (Structure, Origin, Turns, Seed, Pieces) = (structure, origin, turns, seed, pieces);
        Box = new BlockBox(
            pieces.Min(p => p.Box.MinX),
            pieces.Min(p => p.Box.MinY),
            pieces.Min(p => p.Box.MinZ),
            pieces.Max(p => p.Box.MaxX),
            pieces.Max(p => p.Box.MaxY),
            pieces.Max(p => p.Box.MaxZ));
    }

    public Structure Structure { get; }

    public BlockCoordinate Origin { get; }

    public int Turns { get; }

    public GenerationSeed Seed { get; }

    public ImmutableArray<PlannedPiece> Pieces { get; }

    /// <summary>Gets the box around every piece.</summary>
    public BlockBox Box { get; }

    /// <summary>Tells whether a piece is in a box.</summary>
    [HotPath]
    public bool HasPieceIn(in BlockBox box)
    {
        if (!Box.Meets(box)) return false;
        foreach (PlannedPiece piece in Pieces)
        {
            if (piece.Box.Meets(box)) return true;
        }

        return false;
    }

    /// <summary>Makes what a save keeps.</summary>
    public StartedStructure ToRecord()
    {
        var record = new StartedStructure { Id = Structure.ObjectId, X = Origin.X, Y = Origin.Y, Z = Origin.Z, Turns = (uint)Turns, Seed = Seed.Value };
        foreach (PlannedPiece piece in Pieces)
        {
            record.Pieces.Add(new StartedPiece
            {
                File = piece.File,
                X = piece.Corner.X,
                Y = piece.Corner.Y,
                Z = piece.Corner.Z,
                Turns = (uint)piece.Turns,
                SizeX = (uint)(piece.Box.MaxX - piece.Box.MinX + 1),
                SizeY = (uint)(piece.Box.MaxY - piece.Box.MinY + 1),
                SizeZ = (uint)(piece.Box.MaxZ - piece.Box.MinZ + 1),
                Variant = (uint)piece.VariantIndex,
            });
        }

        return record;
    }

    /// <summary>Makes the plan that a save keeps.</summary>
    /// <returns><see langword="null"/> for a record that is not whole.</returns>
    public static StructurePlan? Read(StartedStructure record, Structure structure)
    {
        if (record.Pieces.Count == 0 || record.Turns > 3) return null;
        var pieces = ImmutableArray.CreateBuilder<PlannedPiece>(record.Pieces.Count);
        foreach (StartedPiece piece in record.Pieces)
        {
            if (piece.Turns > 3 || piece.SizeX is 0 or > StructureTemplate.MaxSize || piece.SizeY is 0 or > StructureTemplate.MaxSize || piece.SizeZ is 0 or > StructureTemplate.MaxSize) return null;
            StructureVariant? variant = structure.FindVariant(pieces.Count, piece.Variant, piece.File);
            (int x, int y, int z) = variant?.Template.SizeAfter((int)piece.Turns) ?? ((int)piece.SizeX, (int)piece.SizeY, (int)piece.SizeZ);
            var box = new BlockBox(piece.X, piece.Y, piece.Z, (long)piece.X + x - 1, (long)piece.Y + y - 1, (long)piece.Z + z - 1);
            if (!box.HasCoordinates) return null;
            pieces.Add(new PlannedPiece(variant, piece.File, box, (int)piece.Turns));
        }

        return new StructurePlan(structure, new BlockCoordinate(record.X, record.Y, record.Z), (int)record.Turns, new GenerationSeed(record.Seed), pieces.MoveToImmutable());
    }
}

/// <summary>
/// Decides where the structures of a dimension are, the same whatever is asked
/// first, by whichever thread. Nothing it reads is a block: the ground and the
/// biomes come from the generator.
/// </summary>
internal sealed class StructurePlanner
{
    private const string SharedSeed = "nobara.world.structures";

    /// <summary>The squares kept in memory. A search far away starts over.</summary>
    private const int KeptCells = 16384;

    private readonly DimensionGeneration _dimension;
    private readonly PlacedStructure[] _structures;
    private readonly IGroundHeight? _ground;

    // Those of the save, by the columns of chunks that they reach, and by their square.
    private readonly ImmutableArray<StructurePlan> _started;
    private readonly Dictionary<(int X, int Z), List<StructurePlan>> _startedByColumn = [];
    private readonly HashSet<(string Id, int X, int Z)> _startedCells = [];

    private readonly Lock _lock = new();
    private readonly Dictionary<(int Structure, int X, int Z), StructurePlan?> _candidates = [];
    private readonly Dictionary<(int Structure, int X, int Z), StructurePlan?> _plans = [];

    /// <summary>Creates the planner of a dimension.</summary>
    /// <param name="context">The stage that places the structures.</param>
    /// <param name="structures">The structures, the first ones winning.</param>
    /// <param name="ground">Where the ground is; needed by a structure on it or under it.</param>
    /// <param name="started">The structures that the save started.</param>
    public StructurePlanner(StageContext context, IEnumerable<Structure> structures, IGroundHeight? ground, ImmutableArray<StructurePlan> started)
    {
        _dimension = context.Dimension;
        _ground = ground;
        _started = started;
        Generator generator = _dimension.Generator;
        _structures =
        [
            .. structures.Select(s => new PlacedStructure(
                s,
                s.Content.Placement.Seed is { Length: > 0 } name ? _dimension.WorldSeed.Derive(SharedSeed).Derive(name) : context.StageSeed.Derive(s.ObjectId),
                s.IsEverywhereIn(generator) ? null : [.. generator.Biomes.Select(b => s.Biomes[b.Biome.Index])])),
        ];
        foreach (StructurePlan plan in started)
        {
            _startedCells.Add((plan.Structure.ObjectId, CellOf(plan.Origin.X, plan.Structure.Spacing), CellOf(plan.Origin.Z, plan.Structure.Spacing)));
            for (int z = (int)(plan.Box.MinZ >> 5); z <= plan.Box.MaxZ >> 5; z++)
            {
                for (int x = (int)(plan.Box.MinX >> 5); x <= plan.Box.MaxX >> 5; x++)
                {
                    if (!_startedByColumn.TryGetValue((x, z), out List<StructurePlan>? plans)) _startedByColumn.Add((x, z), plans = []);
                    plans.Add(plan);
                }
            }
        }
    }

    /// <summary>Gets whether nothing is ever placed.</summary>
    public bool IsEmpty => _structures.Length == 0 && _started.IsEmpty;

    /// <summary>Gets the structures with a piece in a box, in an order that depends on nothing else.</summary>
    [AllocatingWork("Allocates for the boxes that a structure meets, and once for each square of the world.")]
    public StructurePlan[] Find(in BlockBox box)
    {
        if (IsEmpty) return [];
        List<StructurePlan>? found = null;
        if (_startedByColumn.Count > 0)
        {
            for (long z = box.MinZ >> 5; z <= box.MaxZ >> 5; z++)
            {
                for (long x = box.MinX >> 5; x <= box.MaxX >> 5; x++)
                {
                    if (!_startedByColumn.TryGetValue(((int)x, (int)z), out List<StructurePlan>? plans)) continue;
                    foreach (StructurePlan plan in plans)
                    {
                        if (plan.HasPieceIn(box) && found?.Contains(plan) != true) (found ??= []).Add(plan);
                    }
                }
            }
        }

        foreach (PlacedStructure structure in _structures)
        {
            CellRange cells = structure.CellsAround(box);
            for (int z = cells.MinZ; z <= cells.MaxZ; z++)
            {
                for (int x = cells.MinX; x <= cells.MaxX; x++)
                {
                    if (GetPlan(structure, x, z) is { } plan && plan.HasPieceIn(box)) (found ??= []).Add(plan);
                }
            }
        }

        return found is null ? [] : [.. found];
    }

    /// <summary>Finds the closest origin of a structure, horizontally.</summary>
    /// <param name="objectId">The structure.</param>
    /// <param name="from">The place to start from.</param>
    /// <param name="radius">The largest distance, in blocks.</param>
    /// <param name="cancellation">Stops the search.</param>
    /// <returns>The structure, or <see langword="null"/> when none is that close.</returns>
    public StructurePlan? FindNearest(string objectId, BlockCoordinate from, int radius, CancellationToken cancellation)
    {
        StructurePlan? nearest = null;
        double best = (double)radius * radius;
        foreach (StructurePlan plan in _started)
        {
            if (string.Equals(plan.Structure.ObjectId, objectId, StringComparison.Ordinal)) Take(plan);
        }

        if (Array.Find(_structures, s => string.Equals(s.Structure.ObjectId, objectId, StringComparison.Ordinal)) is not { } structure) return nearest;
        int spacing = structure.Structure.Spacing;
        (int centerX, int centerZ) = (CellOf(from.X, spacing), CellOf(from.Z, spacing));

        // Square after square around the first one: those of a ring are (ring - 1) squares away at least.
        for (int ring = 0; ring <= (radius / spacing) + 1; ring++)
        {
            double closest = Math.Max(0, ring - 1) * (double)spacing;
            if (closest * closest > best) break;
            for (int z = -ring; z <= ring; z++)
            {
                cancellation.ThrowIfCancellationRequested();
                int step = Math.Abs(z) == ring || ring == 0 ? 1 : 2 * ring;
                for (int x = -ring; x <= ring; x += step)
                {
                    if (GetPlan(structure, centerX + x, centerZ + z) is { } plan) Take(plan);
                }
            }
        }

        return nearest;

        void Take(StructurePlan plan)
        {
            double distance = DistanceTo(plan);
            if (distance > best || (distance == best && nearest is not null && (plan.Origin.Z, plan.Origin.X).CompareTo((nearest.Origin.Z, nearest.Origin.X)) >= 0)) return;
            (nearest, best) = (plan, distance);
        }

        double DistanceTo(StructurePlan plan)
        {
            double x = (double)plan.Origin.X - from.X, z = (double)plan.Origin.Z - from.Z;
            return (x * x) + (z * z);
        }
    }

    private static int CellOf(int block, int spacing) => (int)Math.Floor((double)block / spacing);

    // The structure of a square, once the others are known: one that comes before and may be there takes the place, even if a third one refuses it in turn.
    // Finding out would lead from structure to structure, out of any distance.
    private StructurePlan? GetPlan(PlacedStructure structure, int cellX, int cellZ)
    {
        (int, int, int) key = (structure.Structure.Order, cellX, cellZ);
        lock (_lock)
        {
            if (_plans.TryGetValue(key, out StructurePlan? known)) return known;
        }

        StructurePlan? plan = GetCandidate(structure, cellX, cellZ);
        if (plan is not null && IsTaken(plan, structure, cellX, cellZ)) plan = null;
        Keep(_plans, key, plan);
        return plan;
    }

    private bool IsTaken(StructurePlan plan, PlacedStructure structure, int cellX, int cellZ)
    {
        // What the save started stands as it is, the one of this square first.
        if (_startedCells.Contains((structure.Structure.ObjectId, cellX, cellZ))) return true;
        foreach (StructurePlan started in StartedAround(plan.Box))
        {
            if (started.Box.Meets(plan.Box)) return true;
        }

        foreach (PlacedStructure other in _structures)
        {
            if (ReferenceEquals(other, structure)) return false;
            CellRange cells = other.CellsAround(plan.Box);
            for (int z = cells.MinZ; z <= cells.MaxZ; z++)
            {
                for (int x = cells.MinX; x <= cells.MaxX; x++)
                {
                    if (GetCandidate(other, x, z) is { } candidate && candidate.Box.Meets(plan.Box)) return true;
                }
            }
        }

        return false;
    }

    private IEnumerable<StructurePlan> StartedAround(BlockBox box)
    {
        if (_startedByColumn.Count == 0) yield break;
        for (long z = box.MinZ >> 5; z <= box.MaxZ >> 5; z++)
        {
            for (long x = box.MinX >> 5; x <= box.MaxX >> 5; x++)
            {
                if (!_startedByColumn.TryGetValue(((int)x, (int)z), out List<StructurePlan>? plans)) continue;
                foreach (StructurePlan plan in plans) yield return plan;
            }
        }
    }

    private StructurePlan? GetCandidate(PlacedStructure structure, int cellX, int cellZ)
    {
        (int, int, int) key = (structure.Structure.Order, cellX, cellZ);
        lock (_lock)
        {
            if (_candidates.TryGetValue(key, out StructurePlan? known)) return known;
        }

        // Out of the lock: two jobs may both make it, and make the same.
        StructurePlan? candidate = Plan(structure, cellX, cellZ);
        Keep(_candidates, key, candidate);
        return candidate;
    }

    private void Keep(Dictionary<(int Structure, int X, int Z), StructurePlan?> cells, (int Structure, int X, int Z) key, StructurePlan? plan)
    {
        lock (_lock)
        {
            if (cells.Count >= KeptCells) cells.Clear();
            cells[key] = plan;
        }
    }

    // Every draw is made, in the same order, whatever the structure: those that share a seed share their places and their turns.
    private StructurePlan? Plan(PlacedStructure placed, int cellX, int cellZ)
    {
        Structure structure = placed.Structure;
        Schemas.Structure content = structure.Content;
        GenerationSeed seed = placed.Seed.Derive(cellX, cellZ);
        DerivedRandom random = seed.CreateRandom();
        int room = structure.Spacing - structure.Separation;
        long originX = ((long)cellX * structure.Spacing) + random.NextInt32(room);
        long originZ = ((long)cellZ * structure.Spacing) + random.NextInt32(room);
        bool isThere = random.NextBoolean(content.Placement.HasChance ? content.Placement.Chance : 1);
        int turns = random.NextInt32(4);
        double depth = random.NextDouble();
        if (!isThere || originX is < int.MinValue or > int.MaxValue || originZ is < int.MinValue or > int.MaxValue) return null;
        if (!structure.IsRotated) turns = 0;
        (int x, int z) = ((int)originX, (int)originZ);
        long y = content.HeightCase switch
        {
            Schemas.Structure.HeightOneofCase.Surface => (long)_ground!.GetHeight(x, z) + 1 + content.Surface.Offset,
            Schemas.Structure.HeightOneofCase.Buried => (long)_ground!.GetHeight(x, z) - content.Buried.MinDepth - (int)(depth * (content.Buried.MaxDepth - content.Buried.MinDepth + 1)),
            _ => content.Fixed.Y,
        };
        StructurePlacement placement = content.Placement;
        if (y < _dimension.MinY || y > _dimension.MaxY || (placement.HasMin && y < placement.Min) || (placement.HasMax && y > placement.Max)) return null;
        var origin = new BlockCoordinate(x, (int)y, z);
        if (placed.Biomes is { } biomes && !biomes[_dimension.Biomes!.Select(origin)]) return null;

        var pieces = ImmutableArray.CreateBuilder<PlannedPiece>(structure.Pieces.Length);
        for (int i = 0; i < structure.Pieces.Length; i++)
        {
            StructurePiece piece = structure.Pieces[i];
            DerivedRandom draw = seed.Derive((ulong)i).CreateRandom();
            int drawn = draw.NextWeighted(piece.Weights.AsSpan());
            StructureVariant variant = piece.Variants[drawn];
            (int sizeX, int sizeY, int sizeZ) = variant.Template.SizeAfter(piece.Turns);
            BlockBox box = new BlockBox(piece.X, piece.Y, piece.Z, piece.X + sizeX - 1, piece.Y + sizeY - 1, piece.Z + sizeZ - 1).Turn(turns).Move(x, y, z);

            // A piece cut by the band would leave broken blocks: there is no structure there.
            if (!box.HasCoordinates || box.MinY < _dimension.MinY || box.MaxY > _dimension.MaxY) return null;
            pieces.Add(new PlannedPiece(variant, variant.Template.File, box, (piece.Turns + turns) & 3) { VariantIndex = drawn });
        }

        return new StructurePlan(structure, origin, turns, seed, pieces.MoveToImmutable());
    }

    /// <summary>A structure as a dimension places it.</summary>
    private sealed record PlacedStructure(Structure Structure, GenerationSeed Seed, bool[]? Biomes)
    {
        /// <summary>Gets the squares whose structure may reach a box.</summary>
        public CellRange CellsAround(in BlockBox box)
        {
            int spacing = Structure.Spacing, reach = Structure.Reach;
            return new CellRange(ToCell(box.MinX - reach), ToCell(box.MinZ - reach), ToCell(box.MaxX + reach), ToCell(box.MaxZ + reach));

            int ToCell(long block) => (int)Math.Floor((double)block / spacing);
        }
    }

    private readonly record struct CellRange(int MinX, int MinZ, int MaxX, int MaxZ);
}
