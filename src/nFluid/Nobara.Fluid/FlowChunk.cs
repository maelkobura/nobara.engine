// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>The cells that wait for one rate of update, in a chunk: the fluids of the same viscosity share a wave.</summary>
internal sealed class FlowWave
{
    /// <summary>The cells woken since the last step.</summary>
    public readonly ulong[] Waiting = new ulong[Chunk.Volume / 64];

    /// <summary>The cells to update now: those of the last step that the budget has not reached yet.</summary>
    public readonly ulong[] Due = new ulong[Chunk.Volume / 64];

    public bool HasWaiting;
    public int DueCount;

    /// <summary>The word of <see cref="Due"/> where the updates go on, so that every cell gets its turn.</summary>
    public int Cursor;

    /// <summary>The number of the last step: the clock of the dimension over the viscosity.</summary>
    public ulong Step;

    [HotPath]
    public void Clear()
    {
        Array.Clear(Waiting);
        Array.Clear(Due);
        HasWaiting = false;
        DueCount = 0;
        Cursor = 0;
    }
}

/// <summary>What the simulation holds for a chunk that has active cells. A chunk at rest has none.</summary>
internal sealed class FlowChunk
{
    /// <summary>The chunk itself among <see cref="Near"/>.</summary>
    public const int Center = 13;

    /// <summary>The chunks around, the chunk itself included, by <see cref="NearIndex"/>; <see langword="null"/> when not in memory.</summary>
    public readonly Chunk?[] Near = new Chunk?[27];

    /// <summary>Whether each chunk around holds fluid, so that a cell of the others is not read.</summary>
    public readonly bool[] HasFluid = new bool[27];

    /// <summary>The cells whose block changed, or whose fluid another module wrote: what depends on them wakes at the next tick.</summary>
    public readonly ulong[] Disturbed = new ulong[Chunk.Volume / 64];

    /// <summary>The cells that depend on a chunk that is not in memory: they wait for it.</summary>
    public readonly ulong[] Blocked = new ulong[Chunk.Volume / 64];

    /// <summary>The directions in which each cell runs, computed at their first use: see <see cref="FlowRule"/>.</summary>
    public readonly ushort[] Directions = new ushort[Chunk.Volume];

    public readonly FlowWave[] Waves;

    /// <summary>The cells of the mode <see cref="FluidMode.Volume"/> to update in this pass; empty in a context without such a fluid, as the two sets below.</summary>
    public readonly ulong[] Volume = [];

    /// <summary>The cells of the chunk that <see cref="VolumeRule"/> wrote in this pass.</summary>
    public readonly ulong[] Moved = [];

    /// <summary>Those among them that got their first fluid or lost their last.</summary>
    public readonly ulong[] Turned = [];

    /// <summary>The cells to write, in the first <see cref="WriteCount"/> elements.</summary>
    public DenseChannelWrite[] Writes = [];

    /// <summary>The cells to wake, or that were written, in the chunks around, packed by <see cref="Pack"/>, in the first <see cref="OutgoingCount"/> elements.</summary>
    public uint[] Outgoing = [];

    /// <summary>The blocks that a fluid would enter and destroys, as packed cells without a wave; the pass hands them to <see cref="SweptBlocks"/>.</summary>
    public readonly List<uint> Swept = [];

    /// <summary>The cells that reactions change, which the pass hands to <see cref="FluidReactor"/>.</summary>
    public readonly List<ReactionHit> Hits = [];

    public Grid Grid = null!;
    public Chunk Chunk = null!;

    /// <summary>Where the layer notes the cells written in this pass; <see langword="null"/> when there are none.</summary>
    public ChunkChanges? Changes;

    public bool HasDisturbed;
    public bool HasBlocked;
    public bool NeedsScan;
    public bool HasStaleDirections;
    public bool IsRunning;
    public bool HasMoved;
    public bool HasTurned;

    /// <summary>Whether a cell of <see cref="Moved"/> lost its last fluid.</summary>
    public bool HasEmptied;

    /// <summary>Whether the chunk holds a fluid of the mode <see cref="FluidMode.Levels"/>, or held one since it was last searched.</summary>
    public bool HoldsLevels;

    /// <summary>Whether this pass searched the chunk.</summary>
    public bool IsSearched;

    /// <summary>The number of cells of <see cref="Volume"/>.</summary>
    public int VolumeCount;

    /// <summary>The passes that updated cells of <see cref="Volume"/>.</summary>
    public int Rounds;

    /// <summary>The volume that this pass took out of the cells or brought in.</summary>
    public FluidBalance Balance;

    public int WriteCount;
    public int OutgoingCount;

    /// <summary>The cells that the budget lets the chunk update in this tick.</summary>
    public int Quota;

    /// <summary>The updates done in this tick.</summary>
    public int Operations;

    /// <summary>The tick since which cells are due, or 0.</summary>
    public ulong LateSince;

    /// <summary>The squared distance to the nearest player, in chunks.</summary>
    public long Priority;

    // Marks beside a wave in a packed cell.
    private const int WrittenMark = 1 << 11;
    private const int TurnedMark = 1 << 10;

    public FlowChunk(int waves, bool hasVolumes = false)
    {
        Waves = new FlowWave[waves];
        for (int i = 0; i < waves; i++) Waves[i] = new FlowWave();
        if (!hasVolumes) return;
        Volume = new ulong[Chunk.Volume / 64];
        Moved = new ulong[Chunk.Volume / 64];
        Turned = new ulong[Chunk.Volume / 64];
    }

    /// <summary>Gets the number of cells to update now.</summary>
    public int DueCount
    {
        [HotPath]
        get
        {
            int count = 0;
            foreach (FlowWave wave in Waves) count += wave.DueCount;
            return count;
        }
    }

    /// <summary>Gets whether the chunk has work at this tick or at a later one, cells that wait for a chunk apart.</summary>
    public bool HasWork
    {
        [HotPath]
        get
        {
            if (HasDisturbed || NeedsScan) return true;
            foreach (FlowWave wave in Waves)
            {
                if (wave.HasWaiting || wave.DueCount > 0) return true;
            }

            return false;
        }
    }

    /// <summary>Gets the index in <see cref="Near"/> of the chunk of a cell, from coordinates in the chunk that go from -32 to 63.</summary>
    [HotPath]
    public static int NearIndex(int x, int y, int z) => (x >> 5) + 1 + (3 * ((z >> 5) + 1 + (3 * ((y >> 5) + 1))));

    /// <summary>Gets the local index of a cell in its own chunk, from the same coordinates.</summary>
    [HotPath]
    public static int LocalIndex(int x, int y, int z) => (x & 31) + (32 * ((z & 31) + (32 * (y & 31))));

    [HotPath]
    public static uint Pack(int near, int index, int wave) => (uint)index | ((uint)near << 15) | ((uint)wave << 20);

    [HotPath]
    public static (int Near, int Index, int Wave) Unpack(uint packed) => ((int)(packed >> 15) & 31, (int)(packed & 0x7FFF), (int)(packed >> 20));

    [HotPath]
    public void Wake(int index, int wave)
    {
        FlowWave target = Waves[wave];
        target.Waiting[index >> 6] |= 1UL << (index & 63);
        target.HasWaiting = true;
    }

    /// <summary>Wakes a cell from coordinates in the chunk that may lead to the next one, which is told at the end of the pass.</summary>
    [HotPath]
    public void WakeAt(int x, int y, int z, int wave)
    {
        int near = NearIndex(x, y, z);
        int index = LocalIndex(x, y, z);
        if (near == Center)
        {
            Wake(index, wave);
            return;
        }

        // A chunk that is not in memory is searched for flows when it loads.
        if (Near[near] is null) return;
        if (OutgoingCount == Outgoing.Length) Grow();
        Outgoing[OutgoingCount++] = Pack(near, index, wave);
    }

    /// <summary>Tells whether a cell of <see cref="Outgoing"/> was written, rather than woken, and whether it got its first fluid.</summary>
    [HotPath]
    public static bool IsWritten(int wave, out bool turned)
    {
        turned = (wave & TurnedMark) != 0;
        return (wave & WrittenMark) != 0;
    }

    /// <summary>Adds a cell to those of <see cref="Volume"/>.</summary>
    [HotPath]
    public void AddVolume(int index)
    {
        Volume[index >> 6] |= 1UL << (index & 63);
        VolumeCount++;
    }

    /// <summary>Notes a cell that <see cref="VolumeRule"/> wrote, in the chunk or in one around: it is told at the end of the pass.</summary>
    [HotPath]
    public void Note(int near, int index, bool turned, bool emptied)
    {
        if (near != Center)
        {
            if (OutgoingCount == Outgoing.Length) Grow();
            Outgoing[OutgoingCount++] = Pack(near, index, WrittenMark | (turned ? TurnedMark : 0));
            return;
        }

        ulong bit = 1UL << (index & 63);
        Moved[index >> 6] |= bit;
        HasMoved = true;
        HasEmptied |= emptied;
        if (!turned) return;
        Turned[index >> 6] |= bit;
        HasTurned = true;
    }

    /// <summary>Notes a block that a fluid would enter, and which it destroys first, from coordinates in the chunk that may lead to the next one.</summary>
    [HotPath]
    public void Sweep(int x, int y, int z) => Swept.Add(Pack(NearIndex(x, y, z), LocalIndex(x, y, z), 0));

    [HotPath]
    public void Block(int index)
    {
        Blocked[index >> 6] |= 1UL << (index & 63);
        HasBlocked = true;
    }

    /// <summary>Notes that a cell depends on no missing chunk any more.</summary>
    [HotPath]
    public void Release(int index) => Blocked[index >> 6] &= ~(1UL << (index & 63));

    /// <summary>Wakes the cells that waited for a chunk.</summary>
    [HotPath]
    public void Unblock()
    {
        if (!HasBlocked) return;
        FlowWave wave = Waves[0];
        for (int i = 0; i < Blocked.Length; i++) wave.Waiting[i] |= Blocked[i];
        wave.HasWaiting = true;
        Array.Clear(Blocked);
        HasBlocked = false;
    }

    /// <summary>Makes due the cells woken since the last step of each wave whose step comes.</summary>
    [HotPath]
    public void Advance(ulong clock, ReadOnlySpan<int> viscosities, ulong tick)
    {
        for (int w = 0; w < Waves.Length; w++)
        {
            FlowWave wave = Waves[w];
            ulong step = clock / (ulong)viscosities[w];
            if (step == wave.Step) continue;
            wave.Step = step;
            if (!wave.HasWaiting) continue;
            int count = 0;
            for (int i = 0; i < wave.Due.Length; i++)
            {
                ulong due = wave.Due[i] | wave.Waiting[i];
                wave.Due[i] = due;
                count += BitOperations.PopCount(due);
            }

            Array.Clear(wave.Waiting);
            wave.HasWaiting = false;
            wave.DueCount = count;
            if (LateSince == 0) LateSince = tick;
        }
    }

    [HotPath]
    public void Clear()
    {
        foreach (FlowWave wave in Waves) wave.Clear();
        Array.Clear(Near);
        if (HasDisturbed) Array.Clear(Disturbed);
        if (HasBlocked) Array.Clear(Blocked);
        Swept.Clear();
        Hits.Clear();
        Grid = null!;
        Chunk = null!;
        HasDisturbed = false;
        HasBlocked = false;
        NeedsScan = false;
        HasStaleDirections = true;
        IsRunning = false;
        HoldsLevels = false;
        IsSearched = false;
        Changes = null;
        WriteCount = 0;
        OutgoingCount = 0;
        Rounds = 0;
        LateSince = 0;
    }

    [AllocatingWork("The wakes of the chunks around grow to the largest number of a tick.")]
    private void Grow() => Array.Resize(ref Outgoing, Math.Max(256, Outgoing.Length * 2));
}
