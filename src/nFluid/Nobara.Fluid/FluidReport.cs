// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>What the simulation has to do with a cell.</summary>
internal enum FlowState
{
    /// <summary>Nothing: the cell sleeps.</summary>
    Asleep,

    /// <summary>The cell is updated at this step of its fluid or at the next one.</summary>
    Active,

    /// <summary>The cell waits for a chunk that is not in memory.</summary>
    Waiting,
}

/// <summary>A cell of a <see cref="FluidReport"/>.</summary>
/// <param name="Position">The cell, in the terrain.</param>
/// <param name="Cell">What it holds.</param>
/// <param name="Directions">The directions of its flow (<see cref="IFluidSimulation.GetDirections"/>).</param>
/// <param name="State">What the simulation has to do with it.</param>
internal readonly record struct ReportedCell(BlockCoordinate Position, FluidCell Cell, int Directions, FlowState State);

/// <summary>A chunk of a <see cref="FluidReport"/>.</summary>
/// <param name="Chunk">The chunk.</param>
/// <param name="ActiveCells">Its cells to update.</param>
internal readonly record struct ReportedChunk(ChunkCoordinate Chunk, int ActiveCells);

/// <summary>What a server in development mode tells a client about its simulation, for the debug window.</summary>
internal sealed class FluidReport
{
    /// <summary>The most chunks of a report: those with the most active cells.</summary>
    public const int MaximumChunks = 8;

    /// <summary>The most cells of a report: the nearest ones.</summary>
    public const int MaximumCells = 2048;

    /// <summary>The distance to which the cells are looked for, in blocks along each axis.</summary>
    public const int Radius = 12;

    /// <summary>The largest report, in bytes.</summary>
    public const int MaximumSize = 64 + 64 + 2 + (MaximumChunks * 16) + (MaximumCells * 16);

    public FluidActivity Activity { get; init; }

    /// <summary>Gets how late the simulation is; its last tick is the busiest one since the previous report.</summary>
    public FluidBacklog Backlog { get; init; }

    public FluidBalance Balance { get; init; }

    /// <summary>Gets the volume in the chunks in memory around the player, for the fluids whose mode is <see cref="FluidMode.Volume"/>, reservoirs apart.</summary>
    public long Volume { get; init; }

    /// <summary>Gets the number of cells of reservoirs in these chunks.</summary>
    public long Reservoirs { get; init; }

    public IReadOnlyList<ReportedChunk> Chunks { get; init; } = [];

    public IReadOnlyList<ReportedCell> Cells { get; init; } = [];

    /// <summary>Reads what <see cref="ToBytes"/> wrote.</summary>
    /// <returns>The report, or <see langword="null"/> when the bytes are not one.</returns>
    public static FluidReport? Read(ReadOnlySpan<byte> bytes)
    {
        using var reader = new BinaryReader(new MemoryStream(bytes.ToArray()));
        try
        {
            var activity = new FluidActivity(reader.ReadInt32(), reader.ReadInt64(), reader.ReadInt64());
            var backlog = new FluidBacklog(reader.ReadInt32(), reader.ReadInt64(), reader.ReadUInt64(), reader.ReadInt64(), reader.ReadInt64(), new TimeSpan(reader.ReadInt64()));
            var balance = new FluidBalance(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64());
            (long volume, long reservoirs) = (reader.ReadInt64(), reader.ReadInt64());
            var chunks = new ReportedChunk[reader.ReadByte()];
            for (int i = 0; i < chunks.Length; i++) chunks[i] = new ReportedChunk(new ChunkCoordinate(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32()), reader.ReadInt32());
            var cells = new List<ReportedCell>();
            while (reader.BaseStream.Position < reader.BaseStream.Length)
            {
                var position = new BlockCoordinate(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                var cell = FluidCell.FromRaw(reader.ReadUInt16());
                cells.Add(new ReportedCell(position, cell, reader.ReadByte(), (FlowState)reader.ReadByte()));
            }

            return new FluidReport { Activity = activity, Backlog = backlog, Balance = balance, Volume = volume, Reservoirs = reservoirs, Chunks = chunks, Cells = cells };
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>Writes the report for the network.</summary>
    public byte[] ToBytes()
    {
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Activity.Chunks);
        writer.Write(Activity.ActiveCells);
        writer.Write(Activity.WaitingCells);
        writer.Write(Backlog.Chunks);
        writer.Write(Backlog.Cells);
        writer.Write(Backlog.OldestTicks);
        writer.Write(Backlog.Budget);
        writer.Write(Backlog.LastTickOperations);
        writer.Write(Backlog.LastTickDuration.Ticks);
        writer.Write(Balance.Residue);
        writer.Write(Balance.Lost);
        writer.Write(Balance.FromReservoirs);
        writer.Write(Balance.ToReservoirs);
        writer.Write(Balance.FromReactions);
        writer.Write(Balance.ToReactions);
        writer.Write(Volume);
        writer.Write(Reservoirs);
        writer.Write((byte)Chunks.Count);
        foreach (ReportedChunk chunk in Chunks)
        {
            writer.Write(chunk.Chunk.X);
            writer.Write(chunk.Chunk.Y);
            writer.Write(chunk.Chunk.Z);
            writer.Write(chunk.ActiveCells);
        }

        foreach (ReportedCell cell in Cells)
        {
            writer.Write(cell.Position.X);
            writer.Write(cell.Position.Y);
            writer.Write(cell.Position.Z);
            writer.Write((ushort)cell.Cell.Raw);
            writer.Write((byte)cell.Directions);
            writer.Write((byte)cell.State);
        }

        return stream.ToArray();
    }
}
