// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Save;
using Nobara.Voxel;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>Saves the biomes of each chunk with its blocks. Used only when nSave is active.</summary>
[UsesOptionalDependency(SavedGeneration.SaveModuleId)]
internal static class SavedBiomes
{
    /// <summary>Registers the biomes of a context in its saves.</summary>
    /// <param name="context">The context of nWorld, which initializes.</param>
    /// <param name="maps">The biomes.</param>
    public static void Add(ModuleContext context, BiomeMaps maps)
    {
        ChunkContribution contribution = context.Resolve<ISaveParticipants>().AddToChunks(context, "biomes", new Contributor(maps), new ChunkContributorOptions { Reads = [maps.Access] });
        maps.MarkChanged = contribution.MarkChanged;
    }

    private sealed class Contributor(BiomeMaps maps) : IChunkContributor<BiomeMap, BiomeMapRecord>
    {
        public BiomeMapRecord? Capture(Grid terrain, Chunk chunk)
        {
            if (maps.Find(terrain, chunk.Coordinate) is not { } map) return null;
            var record = new BiomeMapRecord();
            foreach (MapBiome biome in map.Palette) record.Biomes.Add(biome.Id);
            record.Cells.Capacity = map.Cells.Length;
            foreach (ulong word in map.Cells) record.Cells.Add(word);
            return record;
        }

        // A record that is not whole is left out: the generator chooses the biomes again.
        public BiomeMap? Read(BiomeMapRecord message, uint version, ChunkContent content)
        {
            if (version != 1 || message.Biomes.Count is 0 or > BiomeMap.CellCount || message.Biomes.Contains(string.Empty)) return null;
            return BiomeMap.TryCreate([.. message.Biomes.Select(maps.Resolve)], [.. message.Cells]);
        }

        public void Load(Grid terrain, ChunkCoordinate chunk, BiomeMap content) => maps.Set(terrain, chunk, content);
    }
}
