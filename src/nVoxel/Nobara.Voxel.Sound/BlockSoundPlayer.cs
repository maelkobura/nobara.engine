// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Audio;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;

namespace Nobara.Voxel.Sound;

/// <summary>
/// Turns the blocks that sound together, those of a batch that were placed or
/// broken or those that grids hit in a step, into the few sounds that are
/// worth playing: one per sound event and per zone of <see cref="ZoneSize"/>
/// blocks, at most <see cref="MaxSoundsPerTick"/> in a tick for each player,
/// each at the middle of the blocks of its zone. On a server, it has no
/// device: it emits each sound to the clients near it
/// (<see cref="IServerSounds"/>), on the terrain at its position, on another
/// grid attached to the entity of the grid.
/// </summary>
internal sealed class BlockSoundPlayer
{
    /// <summary>The edge, in blocks, of the zone in which the blocks of one batch that share a sound make a single sound.</summary>
    public const int ZoneSize = 4;

    /// <summary>The most sounds that blocks start in one tick, whatever the number of batches.</summary>
    public const int MaxSoundsPerTick = 16;

    private const int ZoneShift = 2;

    private readonly IAudioSystem _audio;
    private readonly IVoxelWorlds _worlds;
    private readonly IMultiBlockRegistry _multiBlocks;
    private readonly IGameTime _time;
    private readonly IServerSounds? _server;
    private readonly Dictionary<ZoneKey, int> _zoneIndices = new(MaxSoundsPerTick);
    private readonly Zone[] _zones = new Zone[MaxSoundsPerTick];
    private readonly Dictionary<ulong, GridAnchor> _anchors = [];

    // A grid is followed by one anchor for as long as it lives: the first sound on a grid creates it, which allocates once.
    private readonly Func<Grid, GridAnchor> _createAnchor = static grid => new GridAnchor(grid);
    private ulong _budgetTick = ulong.MaxValue;
    private int _started;
    private int _zoneCount;

    /// <summary>Creates a player.</summary>
    /// <param name="audio">Plays the sounds, on a client.</param>
    /// <param name="worlds">The grids.</param>
    /// <param name="multiBlocks">Tells the origin of a block of several cells.</param>
    /// <param name="time">Gives the tick, for the budget.</param>
    /// <param name="server">Emits the sounds to the clients, on a server; <see langword="null"/> on a client.</param>
    public BlockSoundPlayer(IAudioSystem audio, IVoxelWorlds worlds, IMultiBlockRegistry multiBlocks, IGameTime time, IServerSounds? server = null)
    {
        _audio = audio;
        _worlds = worlds;
        _multiBlocks = multiBlocks;
        _time = time;
        _server = server;
    }

    /// <summary>Plays the sounds of the blocks of a batch.</summary>
    /// <param name="batch">The blocks of the types the handler subscribed to.</param>
    /// <param name="sounds">The sound of each state.</param>
    /// <param name="oldState">Whether the sound is that of the old state, as for a block that breaks.</param>
    [HotPath]
    public void Play(BlockBatchView batch, SoundEvent?[] sounds, bool oldState)
    {
        Begin(_time.Tick);
        for (int i = 0; i < batch.Count; i++)
        {
            if (batch.IsRemoved(i))
            {
                continue;
            }

            BlockChange change = batch[i];
            uint state = oldState ? change.OldState : change.NewState;
            SoundEvent? sound = state < (uint)sounds.Length ? sounds[state] : null;
            if (sound is null)
            {
                continue;
            }

            // One sound for a block of several cells: the origin makes it.
            if (change.MultiBlock != 0 && _multiBlocks.IsMultiBlock(state) && !_multiBlocks.IsOrigin(state))
            {
                continue;
            }

            BlockPosition position = change.Position;
            Add(position.Grid, sound, position.X, position.Y, position.Z, 1f);
        }

        Flush();
    }

    /// <summary>Starts a group of sounds: the zones of the previous group are forgotten, and the budget starts again on a new tick.</summary>
    /// <param name="tick">The number of the tick.</param>
    [HotPath]
    public void Begin(ulong tick)
    {
        if (tick != _budgetTick)
        {
            _budgetTick = tick;
            _started = 0;
        }

        _zoneIndices.Clear();
        _zoneCount = 0;
    }

    /// <summary>Adds the sound of a block to the group: it joins the zone of its sound around it, or opens one while the budget of the tick allows.</summary>
    /// <param name="grid">The identifier of the grid of the block.</param>
    /// <param name="sound">The sound.</param>
    /// <param name="x">The block, in the coordinates of its grid, on X.</param>
    /// <param name="y">On Y.</param>
    /// <param name="z">On Z.</param>
    /// <param name="volume">The volume of the sound; a zone plays at the loudest of its blocks.</param>
    /// <returns><see langword="false"/> when the budget of the tick is spent and the block opened no zone.</returns>
    [HotPath]
    public bool Add(ulong grid, SoundEvent sound, int x, int y, int z, float volume)
    {
        var key = new ZoneKey(grid, sound.Index, x >> ZoneShift, y >> ZoneShift, z >> ZoneShift);
        if (!_zoneIndices.TryGetValue(key, out int index))
        {
            if (_started + _zoneCount == MaxSoundsPerTick)
            {
                return false;
            }

            index = _zoneCount++;
            _zoneIndices.Add(key, index);
            _zones[index] = new Zone { Grid = grid, Sound = sound };
        }

        ref Zone zone = ref _zones[index];
        zone.X += x;
        zone.Y += y;
        zone.Z += z;
        zone.Count++;
        zone.Volume = MathF.Max(zone.Volume, volume);
        return true;
    }

    /// <summary>Starts the sound of each zone of the group, which counts against the budget of the tick.</summary>
    [HotPath]
    public void Flush()
    {
        for (int i = 0; i < _zoneCount; i++)
        {
            Start(in _zones[i]);
            _zones[i] = default;
        }

        _started += _zoneCount;
        _zoneCount = 0;
        _zoneIndices.Clear();
    }

    /// <summary>Plays a sound at a point of a grid: at the point of the world on the terrain, attached to the grid on any other, so that it follows it.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="sound">The sound.</param>
    /// <param name="position">The point, in the world.</param>
    /// <param name="volume">The volume.</param>
    /// <param name="initiator">On a server, the entity whose owner played the sound already, such as the character whose steps its client predicts; <see langword="null"/> for none.</param>
    [HotPath]
    public void PlayOn(Grid grid, SoundEvent sound, in WorldPosition position, float volume, EntityId? initiator = null)
    {
        if (_server is not null)
        {
            var emission = new SoundEmission { Volume = volume, InitiatorEntity = initiator };
            if (grid.IsTerrain)
            {
                _server.Emit(sound, grid.Dimension, position, emission);
            }
            else
            {
                _server.Emit(sound, grid.Dimension, grid.Entity, grid.Transform.InverseTransformPoint(position), emission);
            }

            return;
        }

        if (grid.IsTerrain)
        {
            _audio.PlayAt(sound, position, volume);
            return;
        }

        _audio.PlayAttached(sound, AnchorOf(grid), grid.Transform.InverseTransformPoint(position), volume);
    }

    // The middle of the blocks of the zone, in the frame of the grid: a sound on a grid that moves follows it.
    [HotPath]
    private void Start(in Zone zone)
    {
        Grid? grid = Find(zone.Grid);
        if (grid is null)
        {
            return;
        }

        double x = ((double)zone.X / zone.Count) + 0.5;
        double y = ((double)zone.Y / zone.Count) + 0.5;
        double z = ((double)zone.Z / zone.Count) + 0.5;
        if (grid.IsTerrain)
        {
            // The terrain is not moved: its coordinates are those of the world, which a float cannot hold far from the origin.
            if (_server is not null)
            {
                _server.Emit(zone.Sound!, grid.Dimension, WorldPosition.FromBlocks(x, y, z), new SoundEmission { Volume = zone.Volume });
            }
            else
            {
                _audio.PlayAt(zone.Sound!, WorldPosition.FromBlocks(x, y, z), zone.Volume);
            }

            return;
        }

        if (_server is not null)
        {
            _server.Emit(zone.Sound!, grid.Dimension, grid.Entity, new Vector3((float)x, (float)y, (float)z), new SoundEmission { Volume = zone.Volume });
            return;
        }

        _audio.PlayAttached(zone.Sound!, AnchorOf(grid), new Vector3((float)x, (float)y, (float)z), zone.Volume);
    }

    [HotPath]
    private GridAnchor AnchorOf(Grid grid)
    {
        if (!_anchors.TryGetValue(grid.Identifier, out GridAnchor? anchor) || !ReferenceEquals(anchor.Grid, grid))
        {
            anchor = _createAnchor(grid);
            _anchors[grid.Identifier] = anchor;
        }

        return anchor;
    }

    /// <summary>Finds a grid that is not destroyed by its identifier.</summary>
    /// <param name="identifier">The identifier.</param>
    /// <returns>The grid, or <see langword="null"/>.</returns>
    [HotPath]
    public Grid? Find(ulong identifier)
    {
        IReadOnlyList<Grid> grids = _worlds.Grids;
        for (int i = 0; i < grids.Count; i++)
        {
            if (grids[i].Identifier == identifier && !grids[i].IsDestroyed)
            {
                return grids[i];
            }
        }

        return null;
    }

    [HotPath]
    private readonly record struct ZoneKey(ulong Grid, int Sound, int X, int Y, int Z);

    [HotPath]
    private struct Zone
    {
        public ulong Grid;
        public SoundEvent? Sound;
        public long X;
        public long Y;
        public long Z;
        public int Count;
        public float Volume;
    }

    /// <summary>What a sound of a grid that is not the terrain follows: the transform of the grid, while it exists.</summary>
    private sealed class GridAnchor(Grid grid) : ISoundAnchor
    {
        public Grid Grid { get; } = grid;

        public bool TryGetTransform(out WorldTransform transform)
        {
            if (Grid.IsDestroyed)
            {
                transform = default;
                return false;
            }

            transform = Grid.Transform;
            return true;
        }
    }
}
