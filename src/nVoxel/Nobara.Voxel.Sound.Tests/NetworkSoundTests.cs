// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Audio;
using Nobara.Blocks;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Network.Entities;
using Nobara.Network.Voxel;
using Nobara.Voxel.Sound.Tests.Support;

namespace Nobara.Voxel.Sound.Tests;

/// <summary>
/// The sounds of blocks with a server: a connected client plays the changes
/// of the others from their display events, and a server emits the sounds it
/// simulates instead of playing them.
/// </summary>
public sealed class NetworkSoundTests : IDisposable
{
    private readonly SoundHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void A_display_event_plays_the_place_sound_of_a_new_block_and_the_break_sound_of_a_block_that_becomes_air()
    {
        _harness.Start();
        DisplaySounds display = Display();
        uint stone = _harness.State("stone");
        uint glass = _harness.State("glass");
        SoundEvent place = Sound("stoneplace");
        SoundEvent breaking = Sound("glassbreak");

        List<TestVoice> placed = _harness.Started(() => display.Play(null, new ChunkCoordinate(0, 0, 0), [new ChangedCell(Index(3, 0, 0), Air, stone)]));
        List<TestVoice> broken = _harness.Started(() => display.Play(null, new ChunkCoordinate(0, 0, 0), [new ChangedCell(Index(9, 0, 0), glass, Air)]));

        Assert.Equal(new Vector3(3.5f, 0.5f, 0.5f), Assert.Single(placed).Parameters.Position);
        Assert.Equal(new Vector3(9.5f, 0.5f, 0.5f), Assert.Single(broken).Parameters.Position);
        Assert.NotEqual(placed[0].Buffer, broken[0].Buffer);
        Assert.NotNull(place);
        Assert.NotNull(breaking);
    }

    [Fact]
    public void A_display_event_of_another_player_sounds_and_one_of_the_local_player_does_not()
    {
        _harness.Start();
        DisplaySounds display = Display();
        uint stone = _harness.State("stone");

        List<TestVoice> other = _harness.Started(() => Receive(display, Event(Index(3, 0, 0), stone, localActor: false)));
        List<TestVoice> own = _harness.Started(() => Receive(display, Event(Index(5, 0, 0), stone, localActor: true)));

        Assert.Equal(new Vector3(3.5f, 0.5f, 0.5f), Assert.Single(other).Parameters.Position);
        Assert.Empty(own);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1_000_000_000)]
    [InlineData(-1_000_000_000)]
    public void A_display_event_sounds_at_its_cell_even_far_from_the_origin(int origin)
    {
        _harness.Start();
        _harness.Probe.Listener!.Teleport(WorldPosition.FromBlocks(origin, 0, 0), Quaternion.Identity);
        _harness.Frames(1);
        DisplaySounds display = Display();
        var cell = new BlockCoordinate(origin + 3, 40, -7);
        ChunkCoordinate chunk = VoxelCoordinates.ToChunk(cell);

        List<TestVoice> started = _harness.Started(() => display.Play(null, chunk, [new ChangedCell(VoxelCoordinates.ToIndex(cell), Air, _harness.State("stone"))]));

        Vector3 position = Assert.Single(started).Parameters.Position;
        Assert.Equal(3.5f, position.X, 2);
        Assert.Equal(40.5f, position.Y, 2);
        Assert.Equal(-6.5f, position.Z, 2);
    }

    [Fact]
    public void A_display_event_on_a_grid_follows_the_grid()
    {
        _harness.Start();
        DisplaySounds display = Display();
        Grid moved = _harness.Probe.Moved;

        List<TestVoice> started = _harness.Started(() => display.Play(moved, new ChunkCoordinate(0, 0, 0), [new ChangedCell(Index(1, 0, 0), Air, _harness.State("stone"))]));

        Vector3 expected = moved.Transform.TransformPoint(new Vector3(1.5f, 0.5f, 0.5f)).RelativeTo(default);
        Vector3 position = Assert.Single(started).Parameters.Position;
        Assert.True(Vector3.Distance(expected, position) < 0.01f, $"{position} instead of {expected}");
    }

    [Fact]
    public void The_cells_of_a_destruction_make_one_sound_per_zone_within_the_budget_of_the_tick()
    {
        _harness.Start();
        DisplaySounds display = Display();
        uint stone = _harness.State("stone");

        // Thirty-two cells of one zone of 4 × 4 × 4 blocks: one sound at their middle.
        var zone = new List<ChangedCell>();
        for (int i = 0; i < 32; i++)
        {
            zone.Add(new ChangedCell(Index(i % 4, (i / 4) % 4, i / 16), stone, Air));
        }

        List<TestVoice> one = _harness.Started(() => display.Play(null, new ChunkCoordinate(0, 0, 0), zone.ToArray()));
        Assert.Single(one);

        // Thirty-two zones in one tick: the budget of the tick stops at sixteen sounds.
        var spread = new List<ChangedCell>();
        for (int i = 0; i < 32; i++)
        {
            spread.Add(new ChangedCell(Index((i % 8) * 4, (i / 8) * 4, 16), stone, Air));
        }

        List<TestVoice> many = _harness.Started(() => display.Play(null, new ChunkCoordinate(0, 0, 0), spread.ToArray()));
        Assert.Equal(BlockSoundPlayer.MaxSoundsPerTick, many.Count);
    }

    [Fact]
    public void On_a_server_a_zone_of_blocks_is_emitted_at_its_middle_on_the_terrain_and_on_the_entity_of_another_grid()
    {
        _harness.Start();
        var server = new RecordingServerSounds();
        BlockSoundPlayer player = ServerPlayer(server);
        SoundEvent sound = Sound("stoneplace");
        Grid terrain = _harness.Terrain;
        Grid moved = _harness.Probe.Moved;

        player.Begin(1);
        player.Add(terrain.Identifier, sound, 1_000_000_000, 0, 0, 0.5f);
        player.Add(terrain.Identifier, sound, 1_000_000_001, 0, 0, 1f);
        player.Add(moved.Identifier, sound, 2, 0, 0, 1f);
        player.Flush();

        Assert.Equal(2, server.Emitted.Count);
        RecordingServerSounds.Emission atTerrain = server.Emitted[0];
        Assert.Equal(WorldPosition.FromBlocks(1_000_000_001, 0.5, 0.5), atTerrain.Position);
        Assert.Equal(1f, atTerrain.Options.Volume);
        Assert.Null(atTerrain.Options.InitiatorEntity);
        RecordingServerSounds.Emission onGrid = server.Emitted[1];
        Assert.Equal(moved.Entity, onGrid.Entity);
        Assert.Equal(new Vector3(2.5f, 0.5f, 0.5f), onGrid.Offset);
        Assert.Equal(moved.Dimension, onGrid.Dimension);
    }

    [Fact]
    public void On_a_server_a_sound_on_the_ground_leaves_out_the_owner_of_the_character()
    {
        _harness.Start();
        var server = new RecordingServerSounds();
        BlockSoundPlayer player = ServerPlayer(server);
        SoundEvent sound = Sound("stonestep");
        // Any entity stands for the character: the player only passes it on.
        EntityId character = _harness.Probe.Plain.Entity;
        WorldPosition feet = WorldPosition.FromBlocks(4.5, 1, 4.5);

        player.PlayOn(_harness.Terrain, sound, feet, 1f, character);
        player.PlayOn(_harness.Probe.Moved, sound, _harness.Probe.Moved.Transform.TransformPoint(new Vector3(1, 1, 1)), 0.5f, character);

        Assert.Equal(2, server.Emitted.Count);
        Assert.Equal(feet, server.Emitted[0].Position);
        Assert.Equal(character, server.Emitted[0].Options.InitiatorEntity);
        Assert.Equal(_harness.Probe.Moved.Entity, server.Emitted[1].Entity);
        Assert.True(Vector3.Distance(Vector3.One, server.Emitted[1].Offset) < 0.001f);
        Assert.Equal(character, server.Emitted[1].Options.InitiatorEntity);
        Assert.Equal(0.5f, server.Emitted[1].Options.Volume, 3);
    }

    private uint Air => _harness.Probe.Blocks.Air.DefaultState;

    // A display event as nNetwork.Voxel raises it on a client: its constructor and its flag are internal to nNetwork.Voxel.
    private ChunkDisplayEvent Event(int index, uint state, bool localActor)
    {
        var cells = new[] { new DisplayCell(index, Air, state) };
        var display = (ChunkDisplayEvent)Activator.CreateInstance(
            typeof(ChunkDisplayEvent),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            null,
            [new ChunkCoordinate(0, 0, 0), "hand", BlockActorKind.Entity, 7UL, new NetworkEntityId(3, 1), string.Empty, 1, cells],
            null)!;
        typeof(ChunkDisplayEvent).GetProperty(nameof(ChunkDisplayEvent.IsLocalActor))!.SetValue(display, localActor);
        return display;
    }

    // What nNetwork.Voxel calls for each display event, once nVoxel.Sound subscribed.
    private static void Receive(DisplaySounds display, ChunkDisplayEvent chunkEvent) =>
        typeof(DisplaySounds).GetMethod("OnDisplay", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(display, [chunkEvent]);

    private static int Index(int x, int y, int z) => VoxelCoordinates.ToIndex(new LocalBlockCoordinate(x, y, z));

    private SoundEvent Sound(string name) => _harness.Probe.Context.Resolve<ISoundRegistry>().Get("sound:example.world." + name);

    private DisplaySounds Display()
    {
        VoxelSoundModule module = _harness.SoundModule!;
        return new DisplaySounds(
            module.Sounds!,
            module.Player!,
            _harness.Probe.Worlds,
            _harness.Probe.Context.Resolve<IMultiBlockRegistry>(),
            _harness.Probe.Context.Resolve<IGameTime>(),
            Air);
    }

    private BlockSoundPlayer ServerPlayer(RecordingServerSounds server) => new(
        _harness.Audio,
        _harness.Probe.Worlds,
        _harness.Probe.Context.Resolve<IMultiBlockRegistry>(),
        _harness.Probe.Context.Resolve<IGameTime>(),
        server);

    /// <summary>An emission service that keeps what it is asked to emit.</summary>
    private sealed class RecordingServerSounds : IServerSounds
    {
        public List<Emission> Emitted { get; } = [];

        public bool IsAvailable => true;

        public ServerSoundStatistics Statistics => default;

        public void Emit(SoundEvent sound, DimensionId dimension, in WorldPosition position, in SoundEmission emission = default) =>
            Emitted.Add(new Emission(sound, dimension, position, null, default, emission));

        public void Emit(SoundEvent sound, DimensionId dimension, EntityId entity, Vector3 offset, in SoundEmission emission = default) =>
            Emitted.Add(new Emission(sound, dimension, null, entity, offset, emission));

        public readonly record struct Emission(SoundEvent Sound, DimensionId Dimension, WorldPosition? Position, EntityId? Entity, Vector3 Offset, SoundEmission Options);
    }
}
