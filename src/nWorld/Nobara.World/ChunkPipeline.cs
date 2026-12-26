// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Nobara.Core;
using Nobara.Core.Profiling;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>
/// The stages of a dimension, ready to run, and where each one finds its
/// values in a chunk.
/// </summary>
/// <remarks>
/// A stage sees the chunks around it as the previous stage left them, even
/// when they are further ahead. So a stage writes over the values of the
/// previous ones only when no stage reads them from another chunk; otherwise
/// it writes in a copy, and the old values stay. Which copies exist is known
/// here, once: each is a slot of <see cref="ProtoChunk.Values"/>.
/// </remarks>
internal sealed class ChunkPipeline
{
    private readonly GenerationData[] _data;
    private readonly Array[] _defaults;
    private readonly uint[] _fill;

    internal const string BiomeStageName = "nobara.world.biomes";
    private const string FinishStageName = "nobara.world.finish";

    /// <summary>Creates the pipeline.</summary>
    /// <param name="dimension">The dimension. When its generator chooses biomes, they come before the first stage.</param>
    /// <param name="stages">The stages that modules provide, in order.</param>
    /// <param name="selectorModule">The module of the biome selector, when it is not nWorld.</param>
    /// <param name="fillState">The state of everything under the band.</param>
    /// <param name="opaque">Whether each state stops the sky.</param>
    /// <param name="outputs">What enters the world with the blocks.</param>
    /// <param name="profiler">What measures the stages of nWorld itself.</param>
    public ChunkPipeline(DimensionGeneration dimension, IReadOnlyList<(StageEntry Entry, IGenerationStage Stage)> stages, ModuleContext? selectorModule, uint fillState, ImmutableArray<bool> opaque, IEnumerable<GenerationOutput> outputs, ModuleProfiler profiler)
    {
        Dimension = dimension;
        FillState = fillState;
        FillIsOpaque = fillState < (uint)opaque.Length && opaque[(int)fillState];
        MinChunkY = dimension.MinY >> 5;
        MaxChunkY = dimension.MaxY >> 5;
        _fill = new uint[Chunk.Volume];
        Array.Fill(_fill, fillState);

        List<(string Name, ModuleContext? Module, StageOptions Options, IGenerationStage Stage)> all = [.. stages.Select(s => (s.Entry.Name, (ModuleContext?)s.Entry.Module, s.Entry.Options!, s.Stage))];
        if (dimension.Biomes is { } biomes) all.Insert(0, (BiomeStageName, selectorModule, new StageOptions { Writes = [GenerationData.Biomes] }, new BiomeStage(biomes)));
        all.Add((FinishStageName, null, new StageOptions { Writes = [GenerationData.Blocks, GenerationData.Tops] }, new FinishStage(dimension, fillState, opaque)));
        var data = new List<GenerationData> { GenerationData.Blocks };
        foreach (GenerationData used in all.SelectMany(s => s.Options.Reads.Concat(s.Options.Writes)))
        {
            if (!data.Contains(used)) data.Add(used);
        }

        _data = [.. data];
        _defaults = [.. data.Select(d => d.CreateValues())];

        // Where the values are now, and which stage wrote them.
        int[] slots = new int[data.Count];
        int[] writers = new int[data.Count];
        Array.Fill(slots, PipelineStage.NeverWritten);
        Array.Fill(writers, -1);
        var kinds = new List<GenerationData>();
        Stages = new PipelineStage[all.Count];
        for (int index = 0; index < Stages.Length; index++)
        {
            (string name, ModuleContext? module, StageOptions options, IGenerationStage run) = all[index];
            int[] reads = [.. data.Select((d, i) => options.Reads.Contains(d) ? slots[i] : PipelineStage.Undeclared)];
            int[] writes = new int[data.Count];
            Array.Fill(writes, PipelineStage.Undeclared);
            var preparations = new List<SlotPreparation>();
            for (int i = 0; i < _data.Length; i++)
            {
                if (!options.Writes.Contains(_data[i])) continue;
                int from = slots[i];
                if (from == PipelineStage.NeverWritten || IsReadSince(_data[i], writers[i], index))
                {
                    slots[i] = kinds.Count;
                    kinds.Add(_data[i]);
                    preparations.Add(new SlotPreparation(from, slots[i]));
                }

                writes[i] = slots[i];
                writers[i] = index;
            }

            Stages[index] = new PipelineStage(this, index, name, module, (module?.Profiler ?? profiler).CreateMarker(PipelineStage.MarkerPrefix + name), options.HorizontalRadius, options.VerticalRadius, run, _data, reads, writes, [.. preparations]);
        }

        Slots = [.. kinds];
        BlockSlot = slots[0];
        TopSlot = slots[data.IndexOf(GenerationData.Tops)];
        BiomeSlot = data.IndexOf(GenerationData.Biomes) is >= 0 and int biome ? slots[biome] : PipelineStage.NeverWritten;
        Outputs = [.. outputs.Where(o => data.Contains(o.Data)).Select(o => (o, slots[data.IndexOf(o.Data)])).Where(o => o.Item2 >= 0)];
        MaxHorizontal = Stages.Max(s => s.HorizontalRadius);
        MaxVertical = Stages.Max(s => s.VerticalRadius);

        // How far from a chunk each stage is needed to finish it.
        Reach = new (int Horizontal, int Vertical)[Stages.Length];
        for (int index = Stages.Length - 2; index >= 0; index--)
        {
            Reach[index] = (Reach[index + 1].Horizontal + Stages[index + 1].HorizontalRadius, Reach[index + 1].Vertical + Stages[index + 1].VerticalRadius);
        }

        // Whether a stage after the writer, up to this one, needs the values as they are.
        bool IsReadSince(GenerationData kind, int writer, int index)
        {
            for (int i = writer + 1; i <= index; i++)
            {
                StageOptions options = all[i].Options;
                if (options.Reads.Contains(kind) && (i == index || options.HorizontalRadius > 0 || options.VerticalRadius > 0)) return true;
            }

            return false;
        }
    }

    public DimensionGeneration Dimension { get; }

    /// <summary>Gets the state of everything under the band, 0 for nothing.</summary>
    public uint FillState { get; }

    /// <summary>Gets whether what is under the band stops the sky.</summary>
    public bool FillIsOpaque { get; }

    public int MinChunkY { get; }

    public int MaxChunkY { get; }

    /// <summary>Gets the names of the stages that modules provide, in order.</summary>
    public IEnumerable<string> StageNames => Stages.Where(s => s.Name is not (BiomeStageName or FinishStageName)).Select(s => s.Name);

    /// <summary>Gets the stages, the one that finishes the chunk last.</summary>
    public PipelineStage[] Stages { get; }

    /// <summary>Gets what each slot of a chunk holds.</summary>
    public GenerationData[] Slots { get; }

    /// <summary>Gets, for each stage, how far around a chunk it must have run for the chunk to be finished.</summary>
    public (int Horizontal, int Vertical)[] Reach { get; }

    /// <summary>Gets the slot of the finished blocks.</summary>
    public int BlockSlot { get; }

    /// <summary>Gets the slot of the highest opaque layers.</summary>
    public int TopSlot { get; }

    /// <summary>Gets the slot of the biomes, negative when no stage writes them.</summary>
    public int BiomeSlot { get; }

    /// <summary>Gets what enters the world with the blocks, with the slot of its finished values.</summary>
    public (GenerationOutput Output, int Slot)[] Outputs { get; }

    public int MaxHorizontal { get; }

    public int MaxVertical { get; }

    /// <summary>Gets the number of chunks that a stage may read, its own included.</summary>
    public int AroundCount => ((2 * MaxHorizontal) + 1) * ((2 * MaxHorizontal) + 1) * ((2 * MaxVertical) + 1);

    /// <summary>Tells whether the stages generate a chunk: it is in the band, and its blocks have coordinates.</summary>
    public bool Generates(long x, long y, long z) => y >= MinChunkY && y <= MaxChunkY && HasBlocks(x) && HasBlocks(z);

    /// <summary>Tells whether the blocks of a chunk have coordinates of 32 bits.</summary>
    [HotPath]
    public static bool HasBlocks(long coordinate) => coordinate is >= int.MinValue / VoxelCoordinates.ChunkSize and <= int.MaxValue / VoxelCoordinates.ChunkSize;

    [HotPath]
    public int AroundIndex(int x, int y, int z)
    {
        int width = (2 * MaxHorizontal) + 1;
        return x + MaxHorizontal + (width * (z + MaxHorizontal + (width * (y + MaxVertical))));
    }

    /// <summary>Gets the values of a chunk around another one.</summary>
    [HotPath]
    public Array Read(ProtoChunk chunk, GenerationData data, int slot, int x, int y, int z)
    {
        ProtoChunk? source = x == 0 && y == 0 && z == 0 ? chunk : chunk.Around[AroundIndex(x, y, z)];
        if (source is not null && slot >= 0) return source.Values[slot]!;
        if (ReferenceEquals(data, GenerationData.Blocks) && (long)chunk.Coordinate.Y + y < MinChunkY) return _fill;
        for (int i = 0; i < _data.Length; i++)
        {
            if (ReferenceEquals(_data[i], data)) return _defaults[i];
        }

        throw new InvalidOperationException("The pipeline does not know the data.");
    }
}

/// <summary>A slot that a stage is the first to write: from the values of another slot, or from default values.</summary>
internal readonly record struct SlotPreparation(int From, int To);

/// <summary>A stage of a pipeline.</summary>
internal sealed class PipelineStage
{
    /// <summary>The slot of values that the stage does not declare.</summary>
    public const int Undeclared = -2;

    /// <summary>What the name of the marker of a stage starts with in the profiler.</summary>
    public const string MarkerPrefix = "generation stage ";

    /// <summary>The slot of values that no stage wrote yet.</summary>
    public const int NeverWritten = -1;

    private readonly GenerationData[] _data;
    private readonly int[] _reads;
    private readonly int[] _writes;

    public PipelineStage(ChunkPipeline pipeline, int index, string name, ModuleContext? module, ProfilerMarker marker, int horizontal, int vertical, IGenerationStage stage, GenerationData[] data, int[] reads, int[] writes, SlotPreparation[] preparations)
    {
        Pipeline = pipeline;
        Index = index;
        Name = name;
        Module = module;
        HorizontalRadius = horizontal;
        VerticalRadius = vertical;
        Stage = stage;
        Preparations = preparations;
        Marker = marker;
        _data = data;
        _reads = reads;
        _writes = writes;
    }

    public ChunkPipeline Pipeline { get; }

    public int Index { get; }

    public string Name { get; }

    /// <summary>Gets the module of the stage, or <see langword="null"/> for nWorld itself.</summary>
    public ModuleContext? Module { get; }

    public int HorizontalRadius { get; }

    public int VerticalRadius { get; }

    public IGenerationStage Stage { get; }

    public ProfilerMarker Marker { get; }

    public SlotPreparation[] Preparations { get; }

    /// <summary>Gets the slots that the stage writes.</summary>
    public IEnumerable<int> WriteSlots => _writes.Where(s => s >= 0);

    [HotPath]
    public int WriteSlotOf(GenerationData data)
    {
        for (int i = 0; i < _data.Length; i++)
        {
            if (ReferenceEquals(_data[i], data)) return _writes[i];
        }

        return Undeclared;
    }

    [HotPath]
    public bool TryGetReadSlot(GenerationData data, out int slot)
    {
        slot = Undeclared;
        for (int i = 0; i < _data.Length; i++)
        {
            if (ReferenceEquals(_data[i], data)) slot = _reads[i];
        }

        return slot != Undeclared;
    }

    [HotPath]
    public bool Reaches(int x, int y, int z) =>
        x >= -HorizontalRadius && x <= HorizontalRadius && z >= -HorizontalRadius && z <= HorizontalRadius && y >= -VerticalRadius && y <= VerticalRadius;
}

/// <summary>
/// The last stage of every generator: it keeps the blocks inside the band,
/// and finds the highest opaque block of each column of the chunk.
/// </summary>
internal sealed class FinishStage(DimensionGeneration dimension, uint fillState, ImmutableArray<bool> opaque) : IGenerationStage
{
    private const int Layer = VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize;

    [HotPath]
    public void Run(in StageChunk chunk)
    {
        Span<uint> blocks = chunk.Blocks;
        int bottom = chunk.Origin.Y;
        long above = (long)dimension.MaxY - bottom + 1;
        if (above < VoxelCoordinates.ChunkSize) blocks[((int)above * Layer)..].Clear();
        long under = (long)dimension.MinY - bottom;
        if (under > 0) blocks[..((int)under * Layer)].Fill(fillState);

        Span<sbyte> tops = chunk.Write(GenerationData.Tops);
        tops.Fill(GenerationData.NoTop);
        int missing = Layer;
        for (int y = VoxelCoordinates.ChunkSize - 1; y >= 0 && missing > 0; y--)
        {
            ReadOnlySpan<uint> layer = blocks.Slice(y * Layer, Layer);
            if (!layer.ContainsAnyExcept(0u)) continue;
            for (int i = 0; i < Layer; i++)
            {
                uint state = layer[i];
                if (state == 0 || tops[i] != GenerationData.NoTop || state >= (uint)opaque.Length || !opaque[(int)state]) continue;
                tops[i] = (sbyte)y;
                missing--;
            }
        }
    }
}
