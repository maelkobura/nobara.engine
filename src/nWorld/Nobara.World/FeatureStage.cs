// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>A feature with what the stage of a dimension needs to place it.</summary>
internal sealed class PlacedFeature
{
    public PlacedFeature(Feature feature, int order, Generator generator, GenerationSeed stageSeed, bool[] isMultiBlock)
    {
        Feature = feature;
        Order = order;
        Shape = feature.Shape;
        Extent = feature.Extent;
        IsWhole = Shape.IsWhole;
        IsMultiBlock = isMultiBlock;
        Schemas.FeaturePlacement placement = feature.Content.Placement;
        IsOnSurface = feature.IsOnSurface;
        Count = placement.Count;
        MinY = placement.HasMin ? placement.Min : int.MinValue;
        MaxY = placement.HasMax ? placement.Max : int.MaxValue;
        Support = feature.Support;
        Replace = feature.Replace;
        Fall = FeatureReach.FallOf(feature);
        Biomes = feature.GrowsEverywhereIn(generator) ? null : [.. generator.Biomes.Select(b => feature.Biomes[b.Biome.Index])];

        // By identifier: a feature that a module adds leaves the draws of the others as they are.
        Seed = stageSeed.Derive(feature.ObjectId);
    }

    public Feature Feature { get; }

    /// <summary>Gets the place of the feature among those of the stage: the first ones win.</summary>
    public int Order { get; }

    public IFeatureShape Shape { get; }

    public FeatureExtent Extent { get; }

    public bool IsWhole { get; }

    public bool[] IsMultiBlock { get; }

    public bool IsOnSurface { get; }

    public double Count { get; }

    public int MinY { get; }

    public int MaxY { get; }

    public bool[]? Support { get; }

    public bool[] Replace { get; }

    /// <summary>Gets how far under the place drawn the feature looks for the ground.</summary>
    public int Fall { get; }

    /// <summary>Gets whether it grows in each biome of the generator, or <see langword="null"/> when it grows everywhere.</summary>
    public bool[]? Biomes { get; }

    public GenerationSeed Seed { get; }

    public override string ToString() => Feature.ObjectId;
}

/// <summary>How far around a chunk the features that touch it are decided, in blocks.</summary>
internal readonly record struct FeatureReach(int Horizontal, int Up, int Down)
{
    /// <summary>How far under the place drawn a feature underground that needs a support looks for one.</summary>
    public const int MaxFall = 8;

    public static int FallOf(Feature feature) => !feature.IsOnSurface && feature.Support is not null ? MaxFall : 0;

    /// <summary>
    /// Gets the reach of features. One that touches the chunk starts within
    /// its extent from it, and is checked over its whole extent: twice as far.
    /// One that is whole is also compared with the others that touch it.
    /// </summary>
    public static FeatureReach Of(IReadOnlyCollection<Feature> features)
    {
        FeatureReach single = Largest(features);
        FeatureReach whole = Largest(features.Where(f => f.Shape.IsWhole));
        return new FeatureReach(
            Math.Max(single.Horizontal, 2 * whole.Horizontal),
            Math.Max(single.Up, 2 * whole.Up),
            Math.Max(single.Down, 2 * whole.Down));

        static FeatureReach Largest(IEnumerable<Feature> features)
        {
            var reach = default(FeatureReach);
            foreach (Feature feature in features)
            {
                (int horizontal, int up, int down) = feature.Extent;
                int fall = FallOf(feature);
                reach = new FeatureReach(
                    Math.Max(reach.Horizontal, 2 * horizontal),
                    Math.Max(reach.Up, down + Math.Max(fall, up)),
                    Math.Max(reach.Down, up + Math.Max(down, fall + 1)));
            }

            return reach;
        }
    }

    /// <summary>Gets the radii of the stage, in chunks.</summary>
    public (int Horizontal, int Vertical) ToChunks() => (ToChunks(Horizontal), ToChunks(Math.Max(Up, Down)));

    private static int ToChunks(int blocks) => (blocks + VoxelCoordinates.ChunkSize - 1) / VoxelCoordinates.ChunkSize;
}

/// <summary>A feature threw while a chunk was generated: its module answers for it, not the one of the stage.</summary>
internal sealed class FeatureBuildException(Feature feature, Exception exception) : Exception($"The feature '{feature}' could not be placed: {exception.Message}", exception)
{
    public ModuleContext? Module { get; } = feature.Module;
}

/// <summary>
/// Places the features of a generator. A chunk finds by itself every feature
/// that touches it, wherever it starts, and places its own part: the chunks
/// that a feature crosses all make the same draws, and all read the blocks
/// that the previous stage left, never those of another feature.
/// </summary>
internal sealed class FeatureStage : IGenerationStage
{
    private readonly PlacedFeature[] _features;
    private readonly GenerationData<int>? _heights;
    private readonly int _minY;
    private readonly int _maxY;
    private readonly DimensionGeneration _dimension;

    // How far from the chunk the extent of a feature that counts may go: that of a whole one, compared with another one.
    private readonly int _margin;

    public FeatureStage(StageContext context, IReadOnlyList<Feature> features, GenerationData<int>? heights, bool[] isMultiBlock)
    {
        Generator generator = context.Dimension.Generator;
        _features = [.. features.Where(f => f.IsAvailable).Select((f, i) => new PlacedFeature(f, i, generator, context.StageSeed, isMultiBlock))];
        _heights = heights;
        _dimension = context.Dimension;
        _margin = _features.Length == 0 ? 0 : 4 * _features.Max(f => Math.Max(f.Extent.Horizontal, Math.Max(f.Extent.Up, f.Extent.Down)));
        _minY = context.Dimension.MinY;
        _maxY = context.Dimension.MaxY;
    }

    /// <summary>Gets whether the module of a feature went off since the stage was created.</summary>
    public bool LacksModule => Array.Exists(_features, f => !f.Feature.IsAvailable);

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        if (_features.Length == 0) return;
        Span<uint> blocks = chunk.Blocks;

        // What each block already belongs to: the first feature wins, and what one needs wins over the leaves of another.
        Span<byte> strengths = stackalloc byte[Chunk.Volume];
        strengths.Clear();
        var bounds = BlockBox.Of(chunk.Coordinate);
        StructurePlan[] structures = _dimension.Structures?.Find(bounds.Grow(_margin)) ?? [];
        foreach (PlacedFeature feature in _features)
        {
            var walk = new FeatureWalk(chunk, feature, _heights, bounds, _minY, _maxY);
            while (walk.MoveNext())
            {
                if (IsInStructure(structures, walk) || !Fits(chunk, walk) || (feature.IsWhole && IsTaken(chunk, walk, structures))) continue;
                Build(chunk, walk, blocks, strengths);
            }
        }
    }

    // No feature grows where it could reach a structure: neither a tree in a house, nor ore in its walls.
    [HotPath]
    private static bool IsInStructure(StructurePlan[] structures, in FeatureWalk walk)
    {
        if (structures.Length == 0) return false;
        BlockBox box = walk.Box;
        foreach (StructurePlan structure in structures)
        {
            if (structure.HasPieceIn(box)) return true;
        }

        return false;
    }

    [HotPath]
    private bool Fits(in StageChunk chunk, in FeatureWalk walk) => !Build(chunk, walk, [], []);

    // Builds the shape, and tells whether it is refused.
    [HotPath]
    private bool Build(in StageChunk chunk, in FeatureWalk walk, Span<uint> blocks, Span<byte> strengths)
    {
        var canvas = new FeatureCanvas(chunk, walk.Feature, walk.Origin, _minY, _maxY, blocks, strengths);
        DerivedRandom random = walk.CreateRandom();
        try
        {
            walk.Feature.Shape.Build(ref canvas, ref random);
        }
        catch (Exception exception)
        {
            throw Failure(walk.Feature.Feature, exception);
        }

        return canvas.IsRefused;
    }

    /// <summary>
    /// Tells whether a whole feature that comes before this one reaches its
    /// extent. That one may be refused in turn for the same reason: finding
    /// out would lead from feature to feature, out of any radius.
    /// </summary>
    [HotPath]
    private bool IsTaken(in StageChunk chunk, in FeatureWalk place, StructurePlan[] structures)
    {
        BlockBox extent = place.Box;
        for (int i = 0; i <= place.Feature.Order; i++)
        {
            PlacedFeature feature = _features[i];
            if (!feature.IsWhole) continue;
            var walk = new FeatureWalk(chunk, feature, _heights, extent, _minY, _maxY);
            while (walk.MoveNext())
            {
                if (i == place.Feature.Order && !walk.IsBefore(place)) break;
                if (!IsInStructure(structures, walk) && Fits(chunk, walk)) return true;
            }
        }

        return false;
    }

    [AllocatingWork("Runs once for a shape that throws, which stops the generation of its chunk.")]
    private static FeatureBuildException Failure(Feature feature, Exception exception) => new(feature, exception);
}

/// <summary>A box of blocks, both corners included. Its corners may be out of the coordinates of blocks.</summary>
[HotPath]
internal readonly record struct BlockBox(long MinX, long MinY, long MinZ, long MaxX, long MaxY, long MaxZ)
{
    public static BlockBox Of(ChunkCoordinate chunk)
    {
        const long Size = VoxelCoordinates.ChunkSize;
        return new BlockBox(chunk.X * Size, chunk.Y * Size, chunk.Z * Size, (chunk.X * Size) + Size - 1, (chunk.Y * Size) + Size - 1, (chunk.Z * Size) + Size - 1);
    }

    /// <summary>Gets whether its blocks have coordinates of 32 bits.</summary>
    public bool HasCoordinates => MinX >= int.MinValue && MinY >= int.MinValue && MinZ >= int.MinValue && MaxX <= int.MaxValue && MaxY <= int.MaxValue && MaxZ <= int.MaxValue;

    /// <summary>Tells whether two boxes share a block.</summary>
    public bool Meets(in BlockBox other) =>
        MinX <= other.MaxX && MaxX >= other.MinX && MinZ <= other.MaxZ && MaxZ >= other.MinZ && MinY <= other.MaxY && MaxY >= other.MinY;

    /// <summary>Moves the box.</summary>
    public BlockBox Move(long x, long y, long z) => new(MinX + x, MinY + y, MinZ + z, MaxX + x, MaxY + y, MaxZ + z);

    /// <summary>Adds blocks on every side.</summary>
    public BlockBox Grow(long blocks) => new(MinX - blocks, MinY - blocks, MinZ - blocks, MaxX + blocks, MaxY + blocks, MaxZ + blocks);

    /// <summary>Turns the box around the block 0, 0, 0 by clockwise quarter turns, as nVoxel turns a grid.</summary>
    public BlockBox Turn(int turns) => turns switch
    {
        0 => this,
        1 => new BlockBox(-MaxZ, MinY, MinX, -MinZ, MaxY, MaxX),
        2 => new BlockBox(-MaxX, MinY, -MaxZ, -MinX, MaxY, -MinZ),
        _ => new BlockBox(MinZ, MinY, -MaxX, MaxZ, MaxY, -MinX),
    };
}

/// <summary>
/// Goes through the places of a feature whose extent touches a box, in an
/// order that does not depend on the box: that of the chunks where they are
/// drawn, along Y, then Z, then X, then that of the draws.
/// </summary>
[HotPath]
internal ref struct FeatureWalk
{
    private const int Size = VoxelCoordinates.ChunkSize;

    private readonly StageChunk _chunk;
    private readonly GenerationData<int>? _heights;
    private readonly BlockBox _target;
    private readonly int _minY;
    private readonly int _maxY;
    private readonly (long X, long Y, long Z) _first;
    private readonly (long X, long Y, long Z) _last;

    // The chunk where the next place is drawn, and its draws.
    private long _x;
    private long _y;
    private long _z;
    private GenerationSeed _seed;
    private DerivedRandom _random;
    private int _count;
    private int _attempt;

    public FeatureWalk(in StageChunk chunk, PlacedFeature feature, GenerationData<int>? heights, in BlockBox target, int minY, int maxY)
    {
        _chunk = chunk;
        Feature = feature;
        _heights = heights;
        _target = target;
        _minY = minY;
        _maxY = maxY;
        (int horizontal, int up, int down) = feature.Extent;

        // On the surface, a place belongs to a column of chunks. Underground, only the chunks of the band have places.
        long low = feature.IsOnSurface ? chunk.Coordinate.Y : Math.Max((target.MinY - up) >> 5, minY >> 5);
        long high = feature.IsOnSurface ? chunk.Coordinate.Y : Math.Min((target.MaxY + down + feature.Fall) >> 5, maxY >> 5);
        _first = ((target.MinX - horizontal) >> 5, low, (target.MinZ - horizontal) >> 5);
        _last = ((target.MaxX + horizontal) >> 5, high, (target.MaxZ + horizontal) >> 5);
        (_x, _y, _z) = (_first.X - 1, low, _first.Z);
    }

    public PlacedFeature Feature { get; }

    /// <summary>Gets the origin of the place found.</summary>
    public BlockCoordinate Origin { get; private set; }

    /// <summary>Gets the extent of the place found.</summary>
    public readonly BlockBox Box
    {
        get
        {
            (int horizontal, int up, int down) = Feature.Extent;
            return new BlockBox((long)Origin.X - horizontal, (long)Origin.Y - down, (long)Origin.Z - horizontal, (long)Origin.X + horizontal, (long)Origin.Y + up, (long)Origin.Z + horizontal);
        }
    }

    /// <summary>Gets the draws of the place found, for its shape.</summary>
    public readonly DerivedRandom CreateRandom() => _seed.Derive((ulong)_attempt).CreateRandom();

    /// <summary>Tells whether the place found comes before that of another walk of the same feature.</summary>
    public readonly bool IsBefore(in FeatureWalk other)
    {
        if (_y != other._y) return _y < other._y;
        if (_z != other._z) return _z < other._z;
        return _x != other._x ? _x < other._x : _attempt < other._attempt;
    }

    public bool MoveNext()
    {
        while (true)
        {
            // Every draw is made, whatever becomes of the place: the next ones depend on it.
            while (_attempt + 1 < _count)
            {
                _attempt++;
                int x = _random.NextInt32(Size);
                int z = _random.NextInt32(Size);
                int y = Feature.IsOnSurface ? 0 : _random.NextInt32(Size);
                if (TryPlace(x, y, z)) return true;
            }

            if (!NextChunk()) return false;
        }
    }

    private bool NextChunk()
    {
        do
        {
            _x++;
            if (_x > _last.X)
            {
                _x = _first.X;
                _z++;
            }

            if (_z > _last.Z)
            {
                _z = _first.Z;
                _y++;
            }

            if (_y > _last.Y) return false;
        }
        while (!ChunkPipeline.HasBlocks(_x) || !ChunkPipeline.HasBlocks(_z));

        _seed = Feature.IsOnSurface ? Feature.Seed.Derive((int)_x, (int)_z) : Feature.Seed.Derive((int)_x, (int)_y, (int)_z);
        _random = _seed.CreateRandom();
        int whole = (int)Feature.Count;
        _count = whole + (_random.NextBoolean(Feature.Count - whole) ? 1 : 0);
        _attempt = -1;
        return true;
    }

    // Finds the height of a place, then checks what does not depend on the shape, the cheapest first.
    private bool TryPlace(int localX, int localY, int localZ)
    {
        (int horizontal, int up, int down) = Feature.Extent;
        long x = (_x * Size) + localX;
        long z = (_z * Size) + localZ;
        if (x + horizontal < _target.MinX || x - horizontal > _target.MaxX || z + horizontal < _target.MinZ || z - horizontal > _target.MaxZ) return false;
        if (x - horizontal < int.MinValue || x + horizontal > int.MaxValue || z - horizontal < int.MinValue || z + horizontal > int.MaxValue) return false;
        long ground = _heights is null ? long.MaxValue : _chunk.Read(_heights, (int)(_x - _chunk.Coordinate.X), 0, (int)(_z - _chunk.Coordinate.Z))[localX + (Size * localZ)];
        long y = Feature.IsOnSurface ? ground + 1 : (_y * Size) + localY;
        if (y - Feature.Fall - down > _target.MaxY || y + up < _target.MinY) return false;
        if (Feature.Fall > 0 && !TryFall(x, ref y, z)) return false;
        if (y - down > _target.MaxY || y + up < _target.MinY || y < Feature.MinY || y > Feature.MaxY || y < _minY || y > _maxY) return false;
        if (!Feature.IsOnSurface && y > ground) return false;
        Origin = new BlockCoordinate((int)x, (int)y, (int)z);
        if (Feature.Biomes is { } biomes)
        {
            ChunkCoordinate from = VoxelCoordinates.ToChunk(Origin);
            ushort biome = _chunk.Read(GenerationData.Biomes, from.X - _chunk.Coordinate.X, from.Y - _chunk.Coordinate.Y, from.Z - _chunk.Coordinate.Z)[BiomeMap.ToCell(Origin)];
            if (biome >= biomes.Length || !biomes[biome]) return false;
        }

        return Feature.Fall > 0 || Feature.Support is not { } support || support[Read(x, y - 1, z)];
    }

    // Down to the first floor under the place, such as that of a cave.
    private readonly bool TryFall(long x, ref long y, long z)
    {
        uint here = Read(x, y, z);
        for (int fall = 0; fall <= Feature.Fall; fall++, y--)
        {
            uint under = Read(x, y - 1, z);
            if (Feature.Replace[here] && Feature.Support![under]) return true;
            here = under;
        }

        return false;
    }

    // A height under the lowest block has no coordinate: it is as empty as what is under it.
    private readonly uint Read(long x, long y, long z) => y < int.MinValue ? 0 : _chunk.GetBlock(new BlockCoordinate((int)x, (int)y, (int)z));
}
