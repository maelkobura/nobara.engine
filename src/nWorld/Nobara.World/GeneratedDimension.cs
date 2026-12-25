// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>What the generation of one dimension keeps during a session: its chunks under way, and the heights of its columns.</summary>
internal sealed class GeneratedDimension
{
    private readonly Stack<ProtoChunk> _spareChunks = new();
    private readonly Stack<Array>[] _spareValues;

    public GeneratedDimension(DimensionGeneration generation, Grid grid, ChunkPipeline? pipeline, string? failure, MapBiome[] biomes)
    {
        Biomes = biomes;
        Generation = generation;
        Grid = grid;
        Pipeline = pipeline;
        Failure = failure;
        _spareValues = [.. (pipeline?.Slots ?? []).Select(_ => new Stack<Array>())];
    }

    public DimensionGeneration Generation { get; }

    /// <summary>Gets the terrain.</summary>
    public Grid Grid { get; }

    /// <summary>Gets the stages, or <see langword="null"/> when the dimension cannot be generated.</summary>
    public ChunkPipeline? Pipeline { get; }

    /// <summary>Gets why the dimension cannot be generated.</summary>
    public string? Failure { get; }

    /// <summary>Gets the biomes of the generator, in its order, then the placeholder.</summary>
    public MapBiome[] Biomes { get; }

    public Dictionary<ChunkCoordinate, ProtoChunk> Chunks { get; } = [];

    public Dictionary<(int X, int Z), ColumnHeights> Columns { get; } = [];

    public Dictionary<ChunkCoordinate, ChunkDemand> Demands { get; } = [];

    public ProtoChunk RentChunk(ChunkCoordinate coordinate)
    {
        ProtoChunk chunk = _spareChunks.Count > 0 ? _spareChunks.Pop() : new ProtoChunk(Pipeline!);
        chunk.Coordinate = coordinate;
        return chunk;
    }

    /// <summary>Gives a chunk the memory that a stage writes. Its job clears it or fills it.</summary>
    public void RentValues(ProtoChunk chunk, PipelineStage stage)
    {
        foreach (SlotPreparation slot in stage.Preparations)
        {
            Stack<Array> spare = _spareValues[slot.To];
            chunk.Values[slot.To] = spare.Count > 0 ? spare.Pop() : Pipeline!.Slots[slot.To].CreateValues();
        }
    }

    public void Return(ProtoChunk chunk)
    {
        for (int slot = 0; slot < chunk.Values.Length; slot++)
        {
            if (chunk.Values[slot] is not { } values) continue;
            _spareValues[slot].Push(values);
            chunk.Values[slot] = null;
        }

        chunk.Reset();
        _spareChunks.Push(chunk);
    }

    /// <summary>Lets the memory of the chunks that are not used go.</summary>
    public void Trim()
    {
        _spareChunks.Clear();
        foreach (Stack<Array> spare in _spareValues) spare.Clear();
    }
}

/// <summary>Where a demand is.</summary>
internal enum DemandState
{
    /// <summary>It waits for its turn.</summary>
    Queued,

    /// <summary>It waits for the heights of its column.</summary>
    WaitingForColumn,

    /// <summary>Its chunk goes through the stages.</summary>
    Generating,

    /// <summary>nVoxel may take it.</summary>
    Ready,
}

/// <summary>A chunk that nVoxel asked for and keeps for later.</summary>
internal sealed class ChunkDemand
{
    public GeneratedDimension Dimension = null!;
    public ChunkCoordinate Coordinate;
    public DemandState State;
    public ChunkUrgency Urgency;

    /// <summary>The order of the demand among those as urgent: the oldest is served first.</summary>
    public long Sequence;

    /// <summary>Changes with each step: a list that holds the demand with an older stamp ignores it.</summary>
    public long Stamp;

    /// <summary>The place in the list of the demands.</summary>
    public int Index;

    public ColumnHeights? Column;

    /// <summary>The chunk, or <see langword="null"/> for a chunk under the band.</summary>
    public ProtoChunk? Chunk;

    /// <summary>Why the chunk cannot be generated.</summary>
    public string? Failure;

    public long ReadySince;
}

/// <summary>A demand held by a list, for as long as its stamp does not change.</summary>
internal readonly record struct DemandTicket(ChunkDemand Demand, long Stamp)
{
    public bool IsCurrent => Demand.Stamp == Stamp;
}

/// <summary>The place of a demand in the queue.</summary>
internal readonly record struct DemandKey(ChunkUrgency Urgency, long Sequence) : IComparable<DemandKey>
{
    public int CompareTo(DemandKey other)
    {
        int urgency = Urgency.CompareTo(other.Urgency);
        return urgency != 0 ? urgency : Sequence.CompareTo(other.Sequence);
    }
}

/// <summary>
/// The highest opaque blocks of a column of chunks once it is generated,
/// found from the finished chunks, from the top of the band down.
/// </summary>
internal sealed class ColumnHeights
{
    public ColumnHeights() => Unused = new LinkedListNode<ColumnHeights>(this);

    public GeneratedDimension Dimension = null!;
    public int X;
    public int Z;

    /// <summary>The next chunk to ask for, down from the top.</summary>
    public int NextY;

    /// <summary>The number of columns of blocks whose highest block is not found.</summary>
    public int Missing;

    public bool IsComplete;
    public string? Failure;

    /// <summary>What needs the heights.</summary>
    public int References;

    /// <summary>Gets the heights, X first.</summary>
    public int[] Heights { get; } = new int[VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize];

    /// <summary>Gets the chunks being finished, from the highest.</summary>
    public List<ProtoChunk> Chunks { get; } = [];

    /// <summary>Gets the demands that wait for the heights.</summary>
    public List<DemandTicket> Waiting { get; } = [];

    public LinkedListNode<ColumnHeights> Unused { get; }

    public void Start(GeneratedDimension dimension, int x, int z)
    {
        Dimension = dimension;
        X = x;
        Z = z;
        NextY = dimension.Pipeline!.MaxChunkY;
        Missing = Heights.Length;
        IsComplete = false;
        Failure = null;
        References = 0;
        Array.Fill(Heights, int.MinValue);
    }

    /// <summary>Takes the highest blocks of a finished chunk; the chunks come from the highest.</summary>
    public void Take(ProtoChunk chunk)
    {
        ReadOnlySpan<sbyte> tops = chunk.Tops;
        int bottom = chunk.Coordinate.Y * VoxelCoordinates.ChunkSize;
        for (int i = 0; i < Heights.Length; i++)
        {
            if (Heights[i] != int.MinValue || tops[i] == GenerationData.NoTop) continue;
            Heights[i] = bottom + tops[i];
            Missing--;
        }
    }

    /// <summary>Ends the search: where nothing is found, the highest block is that of the fill, if it is opaque.</summary>
    public void Complete(int fillHeight)
    {
        if (Missing > 0)
        {
            foreach (ref int height in Heights.AsSpan())
            {
                if (height == int.MinValue) height = fillHeight;
            }
        }

        IsComplete = true;
    }
}

/// <summary>A generated chunk that nVoxel takes in a job. The loop thread takes it back once <see cref="IsTaken"/> is set.</summary>
internal sealed class ChunkDelivery
{
    public GeneratedDimension Dimension = null!;
    public ChunkCoordinate Coordinate;
    public ProtoChunk? Chunk;
    public ColumnHeights? Column;
    public uint FillState;
    public string? Failure;

    /// <summary>What threw while its values were put in the chunk, written before <see cref="IsTaken"/>.</summary>
    public (GenerationOutput Output, Exception Exception)? OutputFailure;
    private volatile bool _isTaken;

    public bool IsTaken
    {
        [HotPath]
        get => _isTaken;
        [HotPath]
        set => _isTaken = value;
    }
}
