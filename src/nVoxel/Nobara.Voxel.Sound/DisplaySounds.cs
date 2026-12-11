// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Audio;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Game;
using Nobara.Network.Voxel;

namespace Nobara.Voxel.Sound;

/// <summary>
/// The only place where the module uses nNetwork.Voxel, its optional
/// dependency: on a client connected to a server, it plays the sounds of the
/// changes of blocks from the display events that come with them. The
/// changes the server sends are technical writes, which run no hook of
/// nBlocks: without the events, a client would hear only its own actions.
/// </summary>
/// <remarks>
/// A cell that becomes air plays the <c>BreakSound</c> of its old state;
/// any other the <c>PlaceSound</c> of its new state. The cells of an event
/// make their sounds by the zones of <see cref="BlockSoundPlayer"/>, within
/// the budget of the tick it shares with the predicted actions. An event of
/// the local player is skipped: the client played its sounds when it
/// predicted the change. An event lists the first cells of its change only,
/// so a mass change sounds from those.
/// </remarks>
[UsesOptionalDependency(NetworkVoxelModuleId)]
internal sealed class DisplaySounds : IDisposable
{
    /// <summary>The identifier of nNetwork.Voxel.</summary>
    public const string NetworkVoxelModuleId = "nobara.network.voxel";

    private readonly BlockSounds _sounds;
    private readonly BlockSoundPlayer _player;
    private readonly IVoxelWorlds _worlds;
    private readonly IMultiBlockRegistry _multiBlocks;
    private readonly IGameTime _time;
    private readonly uint _air;
    private IDisposable? _subscription;

    // The cells of an event, copied: a display event lists 32 at most.
    private ChangedCell[] _cells = new ChangedCell[32];

    /// <summary>Creates the player of the display events, without subscribing it.</summary>
    /// <param name="sounds">The sounds of the blocks.</param>
    /// <param name="player">Groups and plays the sounds.</param>
    /// <param name="worlds">The grids of the client.</param>
    /// <param name="multiBlocks">Tells the origin of a block of several cells.</param>
    /// <param name="time">Gives the tick, for the budget.</param>
    /// <param name="air">The state of air.</param>
    internal DisplaySounds(BlockSounds sounds, BlockSoundPlayer player, IVoxelWorlds worlds, IMultiBlockRegistry multiBlocks, IGameTime time, uint air)
    {
        _sounds = sounds;
        _player = player;
        _worlds = worlds;
        _multiBlocks = multiBlocks;
        _time = time;
        _air = air;
    }

    /// <summary>Subscribes to the display events of a client.</summary>
    /// <param name="context">The context of the module, a client where nNetwork.Voxel is active.</param>
    /// <param name="sounds">The sounds of the blocks.</param>
    /// <param name="player">Groups and plays the sounds.</param>
    /// <returns>The subscription; dispose it to stop.</returns>
    public static IDisposable Subscribe(ModuleContext context, BlockSounds sounds, BlockSoundPlayer player)
    {
        var display = new DisplaySounds(
            sounds,
            player,
            context.Resolve<IVoxelWorlds>(),
            context.Resolve<IMultiBlockRegistry>(),
            context.Resolve<IGameTime>(),
            context.Resolve<IBlockRegistry>().Air.DefaultState);
        display._subscription = context.Resolve<INetworkChunks>().SubscribeDisplayEvents(context, display.OnDisplay);
        return display;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _subscription?.Dispose();
        _subscription = null;
    }

    /// <summary>Plays the sounds of the cells of a display event.</summary>
    /// <param name="grid">The grid of the event, or <see langword="null"/> for the terrain of the client.</param>
    /// <param name="chunk">The chunk of the cells.</param>
    /// <param name="cells">The cells, with the states of the client.</param>
    [HotPath]
    internal void Play(Grid? grid, ChunkCoordinate chunk, ReadOnlySpan<ChangedCell> cells)
    {
        grid ??= FindTerrain();
        if (grid is null || grid.IsDestroyed)
        {
            return;
        }

        int baseX = chunk.X * VoxelCoordinates.ChunkSize;
        int baseY = chunk.Y * VoxelCoordinates.ChunkSize;
        int baseZ = chunk.Z * VoxelCoordinates.ChunkSize;
        _player.Begin(_time.Tick);
        for (int i = 0; i < cells.Length; i++)
        {
            ChangedCell cell = cells[i];
            if (cell.OldState == cell.NewState)
            {
                continue;
            }

            bool broken = cell.NewState == _air;
            uint state = broken ? cell.OldState : cell.NewState;
            SoundEvent?[] table = broken ? _sounds.Break : _sounds.Place;
            if (state >= (uint)table.Length || table[state] is not { } sound)
            {
                continue;
            }

            // One sound for a block of several cells: the origin makes it.
            if (_multiBlocks.IsMultiBlock(state) && !_multiBlocks.IsOrigin(state))
            {
                continue;
            }

            int index = cell.LocalIndex;
            int x = baseX + (index & (VoxelCoordinates.ChunkSize - 1));
            int z = baseZ + ((index >> 5) & (VoxelCoordinates.ChunkSize - 1));
            int y = baseY + (index >> 10);
            _player.Add(grid.Identifier, sound, x, y, z, 1f);
        }

        _player.Flush();
    }

    [HotPath]
    private void OnDisplay(ChunkDisplayEvent display)
    {
        if (display.IsLocalActor)
        {
            return;
        }

        IReadOnlyList<DisplayCell> cells = display.Cells;
        if (_cells.Length < cells.Count)
        {
            Array.Resize(ref _cells, cells.Count);
        }

        for (int i = 0; i < cells.Count; i++)
        {
            DisplayCell cell = cells[i];
            _cells[i] = new ChangedCell(cell.LocalIndex, cell.OldState, cell.NewState);
        }

        Play(display.Grid, display.Chunk, _cells.AsSpan(0, cells.Count));
    }

    // A client sees one dimension at a time: its terrain is the only one it holds.
    [HotPath]
    private Grid? FindTerrain()
    {
        IReadOnlyList<Grid> grids = _worlds.Grids;
        for (int i = 0; i < grids.Count; i++)
        {
            if (grids[i].IsTerrain && !grids[i].IsDestroyed)
            {
                return grids[i];
            }
        }

        return null;
    }
}
