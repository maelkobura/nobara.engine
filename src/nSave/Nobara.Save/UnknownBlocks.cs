// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core.Logging;
using Nobara.Voxel;

namespace Nobara.Save;

/// <summary>
/// The blocks that an open world holds and that the context lacks, or whose
/// states changed, with the number of cells read with them. Jobs count them
/// as they read chunks; the loop thread tells of each block once, then of the
/// totals when the world closes.
/// </summary>
internal sealed class UnknownBlocks(IBlockRegistry blocks, IOriginalStates originals)
{
    private readonly Lock _lock = new();
    private readonly SortedDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private bool _hasNew;

    /// <summary>Counts the cells of a chunk that hold another state than the one they were saved with.</summary>
    /// <param name="content">The chunk, as it was read.</param>
    public void Count(ChunkContent content)
    {
        if (!content.HasOriginalStates) return;
        var counts = new Dictionary<uint, long>();
        for (int cell = 0; cell < Chunk.Volume; cell++)
        {
            uint original = content.GetOriginalState(cell);
            if (original != 0) counts[original] = counts.GetValueOrDefault(original) + 1;
        }

        lock (_lock)
        {
            foreach ((uint original, long count) in counts)
            {
                string state = originals.GetIdentifier(original);
                string block = StableStateMap.BlockOf(state);
                if (!_entries.TryGetValue(block, out Entry? entry))
                {
                    entry = new Entry(state);
                    _entries.Add(block, entry);
                    _hasNew = true;
                }

                entry.Cells += count;
            }
        }
    }

    /// <summary>Warns once of each block met since the last call.</summary>
    public void WarnOfNew(Logger logger, string world)
    {
        lock (_lock)
        {
            if (!_hasNew) return;
            _hasNew = false;
            foreach ((string block, Entry entry) in _entries)
            {
                if (entry.IsTold) continue;
                entry.IsTold = true;
                logger.Warning(blocks.TryGet(block, out _)
                    ? $"World '{world}' holds states that '{block}' no longer has, such as '{entry.Example}' ({entry.Cells} cells so far): each cell shows the closest state, and the save keeps its own until the block changes."
                    : $"World '{world}' holds '{block}', which no module defines ({entry.Cells} cells so far): placeholders stand for it, and the save keeps it until they are broken.");
            }
        }
    }

    /// <summary>Tells how many cells were read with each block since the world opened.</summary>
    public void Summarize(Logger logger, string world)
    {
        lock (_lock)
        {
            if (_entries.Count == 0) return;
            logger.Info($"Unknown blocks read from world '{world}' since it opened: {string.Join(", ", _entries.Select(e => $"'{e.Key}' in {e.Value.Cells} cells"))}. A chunk that loaded twice counts twice.");
        }
    }

    private sealed class Entry(string example)
    {
        public string Example { get; } = example;

        public long Cells { get; set; }

        public bool IsTold { get; set; }
    }
}
