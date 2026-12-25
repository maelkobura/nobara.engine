// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Numerics;
using Google.Protobuf;
using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Save.Records;
using Nobara.Save.Tests.Schemas;
using Nobara.Voxel;

namespace Nobara.Save.Tests.Support;

/// <summary>The health of an animal of the test game, persistent.</summary>
internal struct Health
{
    public int Value;
    public int Maximum;
}

/// <summary>A participant of the test game: one number per domain.</summary>
internal sealed class Ledger : ISaveParticipant<int, HealthRecord>
{
    public Dictionary<SaveDomain, int> Values { get; } = [];

    /// <summary>Gets the domains loaded, with the version that wrote them.</summary>
    public List<(SaveDomain Domain, uint Version)> Loaded { get; } = [];

    public int Captures { get; private set; }

    public bool FailCapture { get; set; }

    public bool FailSerialize { get; set; }

    public bool FailLoad { get; set; }

    /// <summary>Gets the domains that left memory.</summary>
    public List<SaveDomain> Unloaded { get; } = [];

    public void Unload(SaveDomain domain) => Unloaded.Add(domain);

    public int Capture(SaveDomain domain)
    {
        if (FailCapture) throw new InvalidOperationException("The ledger cannot be captured.");
        Captures++;
        return Values.GetValueOrDefault(domain);
    }

    public HealthRecord Serialize(int state) =>
        FailSerialize ? throw new InvalidOperationException("The ledger cannot be serialized.") : new HealthRecord { Value = state };

    public void Load(SaveDomain domain, HealthRecord message, uint version)
    {
        if (FailLoad) throw new InvalidOperationException("The ledger cannot be loaded.");
        Values[domain] = message.Value;
        Loaded.Add((domain, version));
    }
}

/// <summary>Players of the test game, without a network.</summary>
internal sealed class FakePlayers : ISavedPlayers
{
    public List<SavedPlayer> List { get; } = [];

    public void Get(List<SavedPlayer> players) => players.AddRange(List);
}

/// <summary>
/// A server with nSave, a world open, and a small game: lamps, pigs whose
/// health is saved, and a ledger that takes part in the save in each domain.
/// </summary>
internal sealed class SaveGame : IDisposable
{
    public const string Pig = "entity:example.save.pig";

    public const string Lamp = """
        <Block><Name>Lamp</Name><Content><Shape>shape:nobara.cube</Shape><States><Int name="level" min="0" max="15"/></States></Content></Block>
        """;

    /// <summary>A block sorted before the lamp, which moves the index of every state of the lamp.</summary>
    public const string Anvil = """
        <Block><Name>Anvil</Name><Content><Shape>shape:nobara.cube</Shape><States><Int name="wear" min="0" max="9"/></States></Content></Block>
        """;

    private const string Entities = """
        <Entity><Name>Pig</Name><Content>
          <Component ref="example.save.health"><Value>10</Value><Maximum>10</Maximum></Component>
        </Content></Entity>
        """;

    /// <summary>Block data that the game changes in place: a number in a box.</summary>
    public static readonly BlockDataType<int[]> Box = new(
        "example.save.box",
        static (value, writer) =>
        {
            BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(sizeof(int)), value[0]);
            writer.Advance(sizeof(int));
        },
        static source => [BinaryPrimitives.ReadInt32LittleEndian(source)]);

    /// <summary>A channel that the game writes in place.</summary>
    public static readonly DenseChannelDefinition Damp = new("example.save.damp", DenseChannelBits.Eight);

    private readonly List<ChunkTicket> _tickets = [];
    private Engine? _engine;

    private SaveGame(SaveHarness harness) => Harness = harness;

    public SaveHarness Harness { get; }

    public Engine Engine => _engine!;

    public ModuleContext Context => Harness.Context;

    public ComponentType<Health> Health { get; private set; }

    /// <summary>Gets the writer of <see cref="Damp"/>.</summary>
    public DenseChannelWriter DampWriter { get; private set; } = null!;

    public Ledger Ledger { get; } = new();

    /// <summary>Gets or sets whether the converter of the health of pigs throws as it reads.</summary>
    public bool FailHealth { get; set; }

    /// <summary>Gets the ledger as registered for each kind of domain.</summary>
    public Dictionary<SaveDomainKind, SaveParticipant> Participants { get; } = [];

    /// <summary>Gets the health of the entities that left the world, and why they did.</summary>
    public List<(int Health, EntityRemovalReason Reason)> Removals { get; } = [];

    public FakePlayers Players { get; } = new();

    public IWorldSaves Saves => Context.Resolve<IWorldSaves>();

    public IGameTime Time => Context.Resolve<IGameTime>();

    public IWorldSessions Sessions => Context.Resolve<IWorldSessions>();

    public IBlockRegistry Blocks => Context.Resolve<IBlockRegistry>();

    public EntityWorld World => Context.Resolve<IEntityWorlds>().TryGet(DimensionId.Default, out EntityWorld? world) ? world : throw new InvalidOperationException("No entity world.");

    public Grid Terrain => Context.Resolve<IVoxelWorlds>().TryGetTerrain(DimensionId.Default, out Grid? terrain) ? terrain! : throw new InvalidOperationException("No terrain.");

    /// <summary>Starts a server whose session opens a world, or creates it.</summary>
    public static SaveGame Start(IStorageBackend backend, string world, bool create, string blocks = Lamp, Action<SaveGame>? configure = null)
    {
        var harness = new SaveHarness { WithSession = true, Resources = SaveHarness.Compile(blocks + Entities) };
        harness.Backends.Add(backend);
        var game = new SaveGame(harness);
        harness.ChooseWorld = saves =>
        {
            if (create) saves.CreateInNextSession(world);
            else saves.OpenInNextSession(world);
        };
        harness.OnInitialize = game.Initialize;
        try
        {
            configure?.Invoke(game);
            game._engine = harness.Start();
        }
        catch
        {
            game.Dispose();
            throw;
        }

        return game;
    }

    public void Dispose()
    {
        _engine?.Dispose();
        _engine = null;
        Harness.Dispose();
    }

    public void Tick(int count = 1)
    {
        for (int i = 0; i < count; i++) Harness.Tick(Engine);
    }

    /// <summary>Loads a chunk of the terrain, and keeps it in memory.</summary>
    public Chunk Load(ChunkCoordinate coordinate) => Load([coordinate])[0];

    /// <summary>Loads chunks of the terrain, and keeps them in memory.</summary>
    public List<Chunk> Load(IReadOnlyList<ChunkCoordinate> coordinates)
    {
        foreach (ChunkCoordinate coordinate in coordinates) _tickets.Add(Context.Resolve<IChunkLoading>().AddTicket(Context, Terrain, coordinate, TicketLevel.Loaded));
        var chunks = new List<Chunk>(coordinates.Count);
        Harness.TickUntil(Engine, () =>
        {
            while (chunks.Count < coordinates.Count && Terrain.Storage.TryGetChunk(coordinates[chunks.Count], out Chunk? chunk)) chunks.Add(chunk!);
            return chunks.Count == coordinates.Count;
        });
        return chunks;
    }

    /// <summary>Fills a chunk with the level of a lamp per block of the world, air for -1.</summary>
    public void Fill(Chunk chunk, Func<int, int, int, int> level)
    {
        uint lamp = LampState(0);
        uint[] states = new uint[Chunk.Volume];
        ChunkCoordinate at = chunk.Coordinate;
        for (int i = 0; i < states.Length; i++)
        {
            int value = level((at.X * 32) + (i & 31), (at.Y * 32) + (i >> 10), (at.Z * 32) + ((i >> 5) & 31));
            states[i] = value < 0 ? 0 : lamp + (uint)value;
        }

        chunk.Fill(states, null);
    }

    /// <summary>Lets the chunks loaded leave memory, with their entities.</summary>
    public void UnloadAll()
    {
        List<ChunkCoordinate> loaded = _tickets.Select(t => t.Chunk).ToList();
        foreach (ChunkTicket ticket in _tickets) ticket.Dispose();
        _tickets.Clear();
        Harness.TickUntil(Engine, () => loaded.TrueForAll(c => !Terrain.Storage.TryGetChunk(c, out _)));

        // Their entities leave at the start of the next frame.
        Tick();
    }

    /// <summary>Places a lamp through a batch, as a game does, so that the height map follows.</summary>
    public void Place(BlockCoordinate position, int level) => Place(position, LampState(level));

    /// <summary>Places a state through a batch, and runs the game until it is there.</summary>
    public void Place(BlockCoordinate position, uint state) => Place([new BlockPlacement(position, state)]);

    /// <summary>Places states through a batch, and runs the game until they are there.</summary>
    public void Place(BlockPlacement[] placements)
    {
        Context.Resolve<IVoxelBatches>().Place(Terrain, BlockActor.OfCommand("test"), BlockCause.Command, placements);
        Harness.TickUntil(Engine, () => Array.TrueForAll(placements, p => Terrain.GetBlock(p.Position) == p.State));
    }

    /// <summary>Breaks blocks through a batch, and runs the game until they are gone.</summary>
    public void Break(params BlockCoordinate[] positions)
    {
        Context.Resolve<IVoxelBatches>().Break(Terrain, BlockActor.OfCommand("test"), BlockCause.Command, positions);
        Harness.TickUntil(Engine, () => Array.TrueForAll(positions, p => Terrain.GetBlock(p) == 0));
    }

    /// <summary>Gets the pigs alive, by persistent identifier; 0 for one that the save never saw.</summary>
    public (ulong Id, int Health)[] LivingPigs()
    {
        PersistentIds.WorldIds ids = ((WorldSaves)Saves).World!.Ids.For(World);
        var pigs = new List<(ulong, int)>();
        foreach (ChunkView view in World.Query(new QueryDescription { All = [Health] }))
        {
            foreach (EntityId pig in view.Entities) pigs.Add((ids.TryGetId(pig, out ulong id) ? id : 0, World.Read(pig, Health).Value));
        }

        return [.. pigs.Order()];
    }

    /// <summary>Finds an entity by its persistent identifier.</summary>
    public EntityId Find(ulong id) =>
        ((WorldSaves)Saves).World!.Ids.For(World).TryGetEntity(id, out EntityId entity) ? entity : throw new InvalidOperationException($"No entity {id}.");

    /// <summary>Puts a lamp in a cell of a chunk.</summary>
    public void SetLamp(Chunk chunk, int cell, int level) => chunk.SetState(cell, LampState(level));

    public uint LampState(int level) => Blocks.Get("block:example.save.lamp").FirstState + (uint)level;

    public EntityId SpawnPig(WorldPosition position, int health)
    {
        EntityId pig = World.Instantiate(Context.Resolve<IEntityWorlds>().GetDefinition(Pig));
        World.Set(pig, Health, new Health { Value = health, Maximum = 10 });
        World.Add(pig, Context.Resolve<IEntityWorlds>().WorldTransform, At(position));
        return pig;
    }

    public void Move(EntityId entity, WorldPosition position) => World.Set(entity, Context.Resolve<IEntityWorlds>().WorldTransform, At(position));

    /// <summary>Asks for a save point and runs the game until it ends.</summary>
    public SavePointResult Save()
    {
        Task<SavePointResult> point = Saves.RequestPoint();
        return Wait(point);
    }

    /// <summary>Runs the game until a task ends.</summary>
    public T Wait<T>(Task<T> task)
    {
        Harness.TickUntil(Engine, () => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Ends the session, which closes the world.</summary>
    public void EndSession()
    {
        Sessions.End();
        Harness.TickUntil(Engine, () => Sessions.State == SessionState.None);
    }

    /// <summary>Gets the states of a chunk as the save holds it, described by this game.</summary>
    public string[] Describe(ChunkRecord record) => Read(record).States.ToArray().Select(Blocks.Describe).ToArray();

    /// <summary>Reads a chunk as the save holds it.</summary>
    public ChunkContent Read(ChunkRecord record)
    {
        var content = new ChunkContent();
        var records = new ChunkRecords(Context.Resolve<IChunkSerialization>(), Blocks, Context.Resolve<IOriginalStates>());
        Assert.True(records.TryRead(record, content, out string? error), error);
        return content;
    }

    public static WorldTransform At(WorldPosition position) => new(position, Quaternion.Identity, Vector3.One);

    private void Initialize(ModuleContext context)
    {
        IEntityWorlds worlds = context.Resolve<IEntityWorlds>();
        Health = worlds.RegisterComponent<Health>(context, "example.save.health");
        worlds.SubscribeRemoving(context, Health, r => Removals.Add((r.World.Read(r.Entity, Health).Value, r.Reason)));
        context.Resolve<IPersistentComponents>().Mark(context, Health, new HealthConverter(this), new PersistentComponentOptions { Version = 2 });
        IChunkSerialization serialization = context.Resolve<IChunkSerialization>();
        serialization.Declare(context, Box);
        serialization.Declare(context, Damp);
        DampWriter = serialization.ClaimWriter(context, Damp);
        foreach (SaveDomainKind kind in Enum.GetValues<SaveDomainKind>())
        {
            Participants.Add(kind, context.Resolve<ISaveParticipants>().Add(context, kind, "ledger", Ledger, new SaveParticipantOptions { Version = 3 }));
        }

        var saves = (WorldSaves)context.Resolve<IWorldSaves>();
        saves.Services = saves.Services with { Players = Players };
    }

    private sealed class HealthConverter(SaveGame game) : IComponentConverter<Health, HealthRecord>
    {
        public HealthRecord Write(in Health value, PersistentReferences references) => new() { Value = value.Value, Maximum = value.Maximum };

        public Health Read(HealthRecord message, in Health current, uint version, PersistentReferences references) =>
            game.FailHealth ? throw new InvalidOperationException("The health cannot be read.") : new() { Value = message.Value, Maximum = message.Maximum };
    }
}

/// <summary>Reads the committed records of a world.</summary>
internal sealed class SavedWorldReader : IDisposable
{
    private readonly StoredRecords _records = new(new SaveCompression(3));
    private readonly IStorageWorld _world;
    private readonly bool _owned;

    /// <summary>Opens a world that is closed.</summary>
    public SavedWorldReader(IStorageBackend backend, string world)
    {
        _world = backend.OpenWorld(world);
        _owned = true;
    }

    /// <summary>Reads the world that a game has open, and leaves it open.</summary>
    public SavedWorldReader(SaveGame game) => _world = ((WorldSaves)game.Saves).Storage!;

    public WorldRecord Metadata => _records.Read(_world, SaveKeys.WorldMetadata, WorldRecord.Parser, static r => r.FormatVersion)!;

    public DimensionRecord? Dimension => _records.Read(_world, SaveKeys.DimensionMetadata(DimensionId.Default), DimensionRecord.Parser, static r => r.FormatVersion);

    public Guid Id => WorldOpening.ToGuid(Metadata.Uuid);

    public ChunkRecord? Chunk(ChunkCoordinate chunk) =>
        _records.Read(_world, SaveKeys.TerrainChunk(DimensionId.Default, chunk), ChunkRecord.Parser, static r => r.FormatVersion);

    /// <summary>Reads the record of a grid other than the terrain.</summary>
    public GridRecord? Grid(ulong grid) =>
        _records.Read(_world, SaveKeys.Grid(DimensionId.Default, grid), GridRecord.Parser, static r => r.FormatVersion);

    /// <summary>Reads a chunk of a grid, where its key tells.</summary>
    public ChunkRecord? GridChunk(StorageKey key) => _records.Read(_world, key, ChunkRecord.Parser, static r => r.FormatVersion);

    public PlayerRecord? Player(Guid player) =>
        _records.Read(_world, SaveKeys.PlayerRecord(player), PlayerRecord.Parser, static r => r.FormatVersion);

    /// <summary>Gets the first block of a chunk, as a game describes it.</summary>
    public string FirstBlock(SaveGame game, ChunkCoordinate chunk) => game.Describe(Chunk(chunk)!)[0];

    /// <summary>Gets the number in the ledger of a domain, or <see langword="null"/> when the save has no section for it.</summary>
    public int? Ledger(SaveDomain domain)
    {
        StorageKey key = StorageKey.Named(domain.Group, SaveKeys.SectionSlot(SaveHarness.TestModuleId, "ledger"));
        return _records.Read(_world, key, Section.Parser, static r => r.FormatVersion) is { } section ? HealthRecord.Parser.ParseFrom(section.Data).Value : null;
    }

    /// <summary>Gets the health of the entities of a chunk, by persistent identifier.</summary>
    public (ulong Id, int Health)[] Pigs(ChunkCoordinate chunk) =>
        Chunk(chunk)?.Entities.Select(e => (e.PersistentId, HealthOf(e))).ToArray() ?? [];

    public static int HealthOf(EntityRecord entity) =>
        HealthRecord.Parser.ParseFrom(entity.Components.Single(c => c.Type == "example.save.health").Data).Value;

    /// <summary>Replaces a blob, such as by a damaged one.</summary>
    public void Overwrite(StorageKey key, byte[] blob)
    {
        using IStorageBatch batch = _world.OpenBatch();
        batch.Write(key, blob);
        batch.Commit();
    }

    /// <summary>Replaces a record.</summary>
    public void Overwrite(StorageKey key, IMessage record) => Overwrite(key, _records.Encode(record));

    public void Dispose()
    {
        if (_owned) _world.Dispose();
    }
}
