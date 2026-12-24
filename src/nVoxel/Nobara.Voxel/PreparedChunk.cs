// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using Nobara.Core;

namespace Nobara.Voxel;

/// <summary>
/// What a chunk takes from the states that a provider produced, worked out in
/// the job of the provider: the palette and its packed indices, the cells
/// that hold a block, and the highest opaque block of each column. The loop
/// thread then only copies it.
/// </summary>
/// <remarks>
/// It is reused from chunk to chunk, and allocates nothing more once a chunk
/// with as many different states was prepared. One
/// thread at a time writes it: the job, then the loop thread once the job
/// ended.
/// </remarks>
internal sealed class PreparedChunk
{
    /// <summary>The top of a column of the chunk without an opaque block.</summary>
    public const sbyte NoTop = -1;

    // Past this number of entries, a hash table finds the entry of a state.
    private const int LinearEntries = 16;
    private const int BucketCount = 1 << 16;

    // Air, then the states by first appearance; it grows with the chunks that have the most.
    private uint[] _entries = new uint[256];
    private readonly ushort[] _indices = new ushort[Chunk.Volume];
    private readonly ulong[] _words = new ulong[Chunk.Volume / 4];
    private readonly ushort[] _cells = new ushort[Chunk.Volume];
    private readonly sbyte[] _tops = new sbyte[VoxelCoordinates.ChunkSize * VoxelCoordinates.ChunkSize];

    // Empty until a chunk has enough states to need it: most never do.
    private ushort[] _buckets = [];
    private int _entryCount;
    private int _cellCount;

    /// <summary>Gets whether every cell holds the same state, which is the only entry.</summary>
    public bool IsUniform { [HotPath] get; [HotPath] private set; }

    /// <summary>Gets the bits of each packed index; 0 when the chunk is uniform.</summary>
    public int Bits { [HotPath] get; [HotPath] private set; }

    /// <summary>Gets whether <see cref="Tops"/> is known: not when a block of the chunk is opaque or not from its block data.</summary>
    public bool HasTops { [HotPath] get; [HotPath] private set; }

    /// <summary>Gets the entries of the palette: air, then the states by first appearance, or the one state of a uniform chunk.</summary>
    public ReadOnlySpan<uint> Entries
    {
        [HotPath]
        get => _entries.AsSpan(0, _entryCount);
    }

    /// <summary>Gets the packed indices, as a palette holds them; empty when the chunk is uniform.</summary>
    public ReadOnlySpan<ulong> Words
    {
        [HotPath]
        get => _words.AsSpan(0, Chunk.Volume / 64 * Bits);
    }

    /// <summary>Gets the local indices of the cells that hold a block, in increasing order.</summary>
    public ReadOnlySpan<ushort> Cells
    {
        [HotPath]
        get => _cells.AsSpan(0, _cellCount);
    }

    /// <summary>Gets the highest opaque layer of the chunk in each of its 32 × 32 columns, X first, or <see cref="NoTop"/>.</summary>
    public ReadOnlySpan<sbyte> Tops
    {
        [HotPath]
        get => _tops;
    }

    /// <summary>Works out everything from the states of a chunk.</summary>
    /// <param name="states">The 32,768 states, by local index.</param>
    /// <param name="opacity">What each state does to the height map, by state index (<see cref="HeightMaps.Opacity"/>).</param>
    [HotPath]
    public void Prepare(ReadOnlySpan<uint> states, ReadOnlySpan<byte> opacity)
    {
        IsUniform = states.IndexOfAnyExcept(states[0]) < 0;
        if (IsUniform)
        {
            _entries[0] = states[0];
            _entryCount = 1;
            Bits = 0;
        }
        else
        {
            BuildEntries(states);
            Pack();
        }

        ListCells(states);
        FindTops(states, opacity);
    }

    // The entries, in the order in which writing the cells one by one in a chunk of air adds them, and the entry of each cell.
    [HotPath]
    private void BuildEntries(ReadOnlySpan<uint> states)
    {
        _entries[0] = 0;
        _entryCount = 1;
        uint last = 0;
        int index = 0;
        for (int i = 0; i < states.Length; i++)
        {
            uint state = states[i];
            if (state != last)
            {
                last = state;
                index = _entryCount <= LinearEntries ? Entries.IndexOf(state) : FindBucket(state);
                if (index < 0) index = Add(state);
            }

            _indices[i] = (ushort)index;
        }
    }

    [HotPath]
    private int Add(uint state)
    {
        int index = _entryCount++;
        if (index == _entries.Length) Array.Resize(ref _entries, index * 2);
        _entries[index] = state;
        if (_entryCount == LinearEntries + 1)
        {
            if (_buckets.Length == 0) Array.Resize(ref _buckets, BucketCount);
            else Array.Clear(_buckets);
            for (int entry = 0; entry < _entryCount; entry++) _buckets[FreeBucket(_entries[entry])] = (ushort)(entry + 1);
        }
        else if (_entryCount > LinearEntries)
        {
            _buckets[FreeBucket(state)] = (ushort)(index + 1);
        }

        return index;
    }

    // Open addressing: a bucket holds the index of an entry plus one, and the table is at most half full.
    [HotPath]
    private int FindBucket(uint state)
    {
        for (int bucket = Bucket(state); ; bucket = (bucket + 1) & (BucketCount - 1))
        {
            int entry = _buckets[bucket] - 1;
            if (entry < 0 || _entries[entry] == state) return entry;
        }
    }

    [HotPath]
    private int FreeBucket(uint state)
    {
        int bucket = Bucket(state);
        while (_buckets[bucket] != 0) bucket = (bucket + 1) & (BucketCount - 1);
        return bucket;
    }

    [HotPath]
    private static int Bucket(uint state) => (int)((state * 2654435769u) >> 16);

    [HotPath]
    private void Pack()
    {
        Bits = Palette.BitsFor(_entryCount);
        if (Bits == 16)
        {
            _indices.AsSpan().CopyTo(MemoryMarshal.Cast<ulong, ushort>(_words.AsSpan()));
            return;
        }

        int perWord = 64 / Bits;
        int cell = 0;
        for (int word = 0; word < Chunk.Volume / perWord; word++)
        {
            ulong packed = 0;
            for (int shift = 0; shift < 64; shift += Bits) packed |= (ulong)_indices[cell++] << shift;
            _words[word] = packed;
        }
    }

    [HotPath]
    private void ListCells(ReadOnlySpan<uint> states)
    {
        _cellCount = 0;
        if (IsUniform && states[0] == 0) return;
        for (int i = 0; i < states.Length; i++)
        {
            // Written in any case, and kept when the cell holds a block.
            _cells[_cellCount] = (ushort)i;
            if (states[i] != 0) _cellCount++;
        }
    }

    [HotPath]
    private void FindTops(ReadOnlySpan<uint> states, ReadOnlySpan<byte> opacity)
    {
        bool opaque = false;
        HasTops = false;
        foreach (uint state in Entries)
        {
            byte kind = state < (uint)opacity.Length ? opacity[(int)state] : HeightMaps.Clear;
            if (kind == HeightMaps.Instance) return;
            opaque |= kind == HeightMaps.Opaque;
        }

        HasTops = true;
        Array.Fill(_tops, NoTop);
        if (!opaque) return;
        int left = _tops.Length;
        for (int y = VoxelCoordinates.ChunkSize - 1; y >= 0 && left > 0; y--)
        {
            ReadOnlySpan<uint> layer = states.Slice(y * _tops.Length, _tops.Length);
            for (int at = 0; at < layer.Length; at++)
            {
                uint state = layer[at];
                if (_tops[at] != NoTop || state >= (uint)opacity.Length || opacity[(int)state] != HeightMaps.Opaque) continue;
                _tops[at] = (sbyte)y;
                left--;
            }
        }
    }
}
