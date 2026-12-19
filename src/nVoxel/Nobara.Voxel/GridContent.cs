// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Voxel;

/// <summary>
/// The chunks of a grid that does not exist yet, such as one that a save
/// holds: <see cref="IVoxelWorlds.CreateGrid(Nobara.Core.ModuleContext, Nobara.Game.DimensionId, GridOptions, GridContent)"/>
/// creates the grid with all of them at once.
/// </summary>
/// <remarks>
/// A background job may fill it, chunk after chunk with the same
/// <see cref="ChunkContent"/>: each chunk is stored in its compact form, so
/// that the loop thread has only to take it. It belongs to one thread at a
/// time. Dispose it when no grid is created with it.
/// </remarks>
public sealed class GridContent : IDisposable
{
    private readonly Dictionary<ChunkCoordinate, Entry> _chunks = [];
    private bool _isTaken;

    /// <summary>Gets the number of chunks.</summary>
    public int ChunkCount => _chunks.Count;

    internal Dictionary<ChunkCoordinate, Entry>.ValueCollection Entries => _chunks.Values;

    /// <summary>Copies a chunk: its blocks, metadata, version, and scheduled ticks. The heights of a column are left out, since only a terrain has some.</summary>
    /// <param name="coordinate">The coordinate of the chunk in the grid.</param>
    /// <param name="content">What the chunk holds; it can be cleared and filled again after the call.</param>
    /// <exception cref="ArgumentException">The chunk was added already, or the content is declined or refused.</exception>
    /// <exception cref="InvalidOperationException">A grid was created with this content, or it is disposed.</exception>
    public void Add(ChunkCoordinate coordinate, ChunkContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        RequireOpen();
        if (content.IsDeclined || content.Refusal is not null) throw new ArgumentException($"The content of chunk {coordinate} is declined or refused.", nameof(content));
        if (_chunks.ContainsKey(coordinate)) throw new ArgumentException($"The chunk {coordinate} was added already.", nameof(coordinate));
        var chunk = new Chunk(coordinate);
        try
        {
            chunk.Fill(content.States, null);
            chunk.ReplaceMetadata(content);
            if (content.Version is { } version) chunk.SetVersion(version);
            _chunks.Add(coordinate, new Entry(chunk, [.. content.TickList]));
        }
        catch
        {
            chunk.Dispose();
            throw;
        }
    }

    /// <summary>Releases the chunks that no grid took.</summary>
    public void Dispose()
    {
        if (!_isTaken)
        {
            foreach (Entry entry in _chunks.Values) entry.Chunk.Dispose();
        }

        _isTaken = true;
        _chunks.Clear();
    }

    internal void RequireOpen()
    {
        if (_isTaken) throw new InvalidOperationException("A grid was created with this content, or it is disposed: fill another one.");
    }

    /// <summary>Leaves the chunks to a grid, which releases them from now on.</summary>
    internal void Take()
    {
        RequireOpen();
        _isTaken = true;
    }

    internal readonly record struct Entry(Chunk Chunk, List<ChunkContent.ScheduledTickValue> Ticks);
}
