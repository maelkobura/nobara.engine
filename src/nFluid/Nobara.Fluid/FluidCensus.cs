// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>
/// Counts what the chunks in memory of a grid hold, for the debug window. A
/// chunk is counted again only when it changed since the last count: a write to the
/// layer raises one of its versions, and a block that is replaced the other one.
/// </summary>
internal sealed class FluidCensus(FluidLayer layer, IFluidRegistry fluids)
{
    private readonly List<Chunk> _chunks = [];
    private readonly FluidCell[] _cells = new FluidCell[Chunk.Volume];
    private Dictionary<Chunk, Entry> _last = new(ReferenceEqualityComparer.Instance);
    private Dictionary<Chunk, Entry> _next = new(ReferenceEqualityComparer.Instance);

    /// <summary>Counts the fluid of a grid.</summary>
    /// <param name="grid">The grid.</param>
    /// <returns>The volume of the fluids whose mode is <see cref="FluidMode.Volume"/>, reservoirs apart, and the number of cells of reservoirs of both modes.</returns>
    public (long Volume, long Reservoirs) Count(Grid grid)
    {
        (long volume, long reservoirs) = (0, 0);
        _chunks.Clear();
        _next.Clear();
        grid.Storage.GetResidentChunks(_chunks);
        foreach (Chunk chunk in _chunks)
        {
            if (!layer.HasFluid(chunk)) continue;
            if (!_last.TryGetValue(chunk, out Entry entry) || entry.Blocks != chunk.Version || entry.Channels != chunk.ChannelVersion) entry = Count(chunk);
            _next.Add(chunk, entry);
            volume += entry.Volume;
            reservoirs += entry.Reservoirs;
        }

        (_last, _next) = (_next, _last);
        _next.Clear();
        _chunks.Clear();
        return (volume, reservoirs);
    }

    private Entry Count(Chunk chunk)
    {
        (int volume, int reservoirs) = (0, 0);
        layer.Copy(chunk, _cells);
        foreach (FluidCell cell in _cells)
        {
            if (cell.IsReservoir) reservoirs++;
            else if (!cell.IsEmpty && fluids.Get(cell) is { Mode: FluidMode.Volume }) volume += cell.Amount;
        }

        return new Entry(chunk.Version, chunk.ChannelVersion, volume, reservoirs);
    }

    private readonly record struct Entry(uint Blocks, uint Channels, int Volume, int Reservoirs);
}
