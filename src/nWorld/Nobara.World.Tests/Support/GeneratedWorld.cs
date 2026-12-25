// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;

namespace Nobara.World.Tests.Support;

/// <summary>A server whose default dimension the generator of the tests makes, and what a test asks of it.</summary>
internal sealed class GeneratedWorld : IDisposable
{
    public const string GeneratorId = "generator:example.worlds.hills";
    public static readonly GenerationSeed Seed = new(20260101);

    private readonly List<IDisposable> _tickets = [];

    public GeneratedWorld(Action<GeneratedWorld>? configure = null)
    {
        Harness.Defaults[VoxelSettings.UnloadDelay] = "0";
        Harness.Type = new GeneratorType(WorldHarness.HillsType)
            .WithBiomeParameters<HillsBiome>("hillsbiome")
            .WithSettings<HillsSettings>("hillssettings")
            .WithStages(stages => (Declare ?? (s => HillsStages.Declare(s, FindBlock)))(stages));
        Harness.OnEnter = context =>
        {
            Generation = context.Resolve<IWorldGeneration>();
            if (WorldSeed is { } seed) Generation.SetWorldSeed(seed);
            _ = Generation.SetGenerator(context, DimensionId.Default, context.Resolve<IGeneratorRegistry>().Get(GeneratorId), Options);
            Sessions.Start();
        };
        configure?.Invoke(this);
        Engine = Harness.With([Worlds(Band, TypeName), .. Mods]).Start();
        Harness.RunUntil(Engine, () => Sessions.State == SessionState.Active);
    }

    public WorldHarness Harness { get; } = new();

    public Engine Engine { get; }

    /// <summary>Gets or sets the stages, instead of those of <see cref="HillsStages"/>.</summary>
    public Action<StageList>? Declare { get; set; }

    /// <summary>Gets or sets the band of the generator, as its resource writes it.</summary>
    public string Band { get; set; } = "<Band min=\"-64\" max=\"95\"/><Fill>block:example.worlds.bedrock</Fill>";

    /// <summary>Gets or sets the type of the generator.</summary>
    public string TypeName { get; set; } = WorldHarness.HillsType;

    /// <summary>Gets the modules that load after the one of the generator.</summary>
    public List<CompiledModule> Mods { get; } = [];

    public GenerationSeed? WorldSeed { get; set; } = Seed;

    public DimensionGeneratorOptions? Options { get; set; }

    public IWorldGeneration Generation { get; set; } = null!;

    public WorldGenerationStatistics Statistics => Generation.Statistics;

    public ModuleContext Context => Harness.PlayContext;

    public IWorldSessions Sessions => Context.Resolve<IWorldSessions>();

    public IChunkLoading Loading => Context.Resolve<IChunkLoading>();

    public IHeightMaps Heights => Context.Resolve<IHeightMaps>();

    public Grid Terrain => Context.Resolve<IVoxelWorlds>().TryGetTerrain(DimensionId.Default, out Grid? terrain) ? terrain! : throw new InvalidOperationException();

    public uint Block(string name) => FindBlock(name)!.DefaultState;

    public BlockType? FindBlock(string name) => Harness.Context.Resolve<IBlockRegistry>().Get("block:example.worlds." + name);

    public void Dispose()
    {
        Engine.Dispose();
        Harness.Dispose();
    }

    public static CompiledModule Worlds(string band, string type = WorldHarness.HillsType) => WorldHarness.Module("example.worlds", $"""
        <Nobara version="1.0.0" namespace="Example/Worlds">
        <Block><Name>Bedrock</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        <Block><Name>Stone</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        <Block><Name>Grass</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        <Block><Name>Log</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        <Block><Name>Leaves</Name><Content><Shape>shape:nobara.cube</Shape><Opacity>cutout</Opacity></Content></Block>
        <Block><Name>Ore</Name><Content><Shape>shape:nobara.cube</Shape></Content></Block>
        <Generator><Name>Hills</Name><Content><Type>{type}</Type>{band}</Content></Generator>
        </Nobara>
        """);

    /// <summary>Every chunk of a box, from the lowest.</summary>
    public static ChunkCoordinate[] Box(int radius, int minY, int maxY, int centerX = 0, int centerZ = 0) =>
        [.. from y in Enumerable.Range(minY, maxY - minY + 1)
            from z in Enumerable.Range(centerZ - radius, (2 * radius) + 1)
            from x in Enumerable.Range(centerX - radius, (2 * radius) + 1)
            select new ChunkCoordinate(x, y, z)];

    public void Hold(ChunkCoordinate chunk) => _tickets.Add(Loading.AddTicket(Harness.Context, Terrain, chunk, TicketLevel.Loaded));

    public void LetGo()
    {
        foreach (IDisposable ticket in _tickets) ticket.Dispose();
        _tickets.Clear();
    }

    public void Tick(int count = 1) => Harness.Tick(Engine, count);

    public void RunUntil(Func<bool> condition) => Harness.RunUntil(Engine, condition);

    /// <summary>Loads chunks, then gets the fingerprint of each one.</summary>
    public Dictionary<ChunkCoordinate, string> Load(params ChunkCoordinate[] chunks)
    {
        foreach (ChunkCoordinate chunk in chunks) Hold(chunk);
        RunUntil(() => chunks.All(c => Loading.GetStatus(Terrain, c).IsLoaded));
        return chunks.ToDictionary(c => c, Fingerprint);
    }

    public uint[] States(ChunkCoordinate chunk)
    {
        Assert.True(Terrain.Storage.TryGetChunk(chunk, out Chunk? loaded));
        uint[] states = new uint[Chunk.Volume];
        for (int i = 0; i < states.Length; i++) states[i] = loaded!.GetState(i);
        return states;
    }

    /// <summary>The blocks of a chunk, and the heights of its column.</summary>
    public string Fingerprint(ChunkCoordinate chunk)
    {
        int[] heights = new int[1024];
        Assert.True(Heights.CopyColumn(Terrain, chunk.X, chunk.Z, heights));
        return Convert.ToHexString(SHA256.HashData([.. MemoryMarshal.AsBytes(States(chunk).AsSpan()), .. MemoryMarshal.AsBytes(heights.AsSpan())]));
    }
}
