// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network;
using Nobara.Network.Voxel;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>The biomes of a chunk as the network carries them.</summary>
/// <param name="serverBiomes">The place of each biome of the chunk in the registry of the server.</param>
/// <param name="cells">The packed cells, as <see cref="BiomeMap.Cells"/> gives them.</param>
internal sealed class SentBiomes(ushort[] serverBiomes, ulong[] cells)
{
    /// <summary>The identifier of nNetwork, an optional dependency.</summary>
    public const string NetworkModuleId = "nobara.network";

    /// <summary>The identifier of nNetwork.Voxel, an optional dependency.</summary>
    public const string ChunksModuleId = "nobara.network.voxel";

    public ushort[] ServerBiomes
    {
        [HotPath]
        get;
    } = serverBiomes;

    public ulong[] Cells
    {
        [HotPath]
        get;
    } = cells;
}

/// <summary>Sends the biomes of each chunk with its blocks, and alone when they change. Used only when nNetwork.Voxel is active.</summary>
[UsesOptionalDependency(SentBiomes.NetworkModuleId)]
[UsesOptionalDependency(SentBiomes.ChunksModuleId)]
internal static class BiomeAttachment
{
    private const string TableName = "world.biomes";

    /// <summary>Registers the attachment and the session table of the biomes, on both sides.</summary>
    /// <param name="context">The context of nWorld, which initializes.</param>
    /// <param name="registry">The biomes of the context.</param>
    /// <param name="maps">The biomes of its chunks.</param>
    public static void Add(ModuleContext context, BiomeRegistry registry, BiomeMaps maps)
    {
        SessionTableRegistration table = context.Resolve<INetwork>().SessionTables.Register(context, TableName, () => [.. registry.Biomes.Select(b => b.ObjectId)]);
        ChunkAttachment<SentBiomes> attachment = context.Resolve<INetworkChunks>().AddAttachment(context, "biomes", new Handler(maps, table));
        if (context.Side == Side.Server) maps.Send = (terrain, chunk, map) => attachment.Set(terrain, chunk, Convert(map));
    }

    // A client does not know what the server does not: it receives the placeholder.
    private static SentBiomes Convert(BiomeMap map)
    {
        ushort[] biomes = new ushort[map.Palette.Length];
        for (int i = 0; i < biomes.Length; i++) biomes[i] = (ushort)map.Palette[i].Shown.Index;
        return new SentBiomes(biomes, map.Cells.ToArray());
    }

    /// <summary>Writes the number of biomes, their indices, and the cells.</summary>
    [HotPath]
    private static void Write(SentBiomes content, ref BitWriter writer)
    {
        writer.WriteVarUInt32((uint)content.ServerBiomes.Length);
        foreach (ushort biome in content.ServerBiomes) writer.WriteVarUInt32(biome);
        foreach (ulong word in content.Cells) writer.WriteUInt64(word);
    }

    /// <summary>Reads what <see cref="Write"/> wrote.</summary>
    /// <returns>The biomes, or <see langword="null"/> when the bytes are malformed.</returns>
    private static SentBiomes? Read(ref BitReader reader)
    {
        uint count = reader.ReadVarUInt32();
        if (reader.HasError || count is 0 or > BiomeMap.CellCount) return null;
        ushort[] biomes = new ushort[count];
        foreach (ref ushort biome in biomes.AsSpan())
        {
            uint index = reader.ReadVarUInt32();
            if (index > ushort.MaxValue) return null;
            biome = (ushort)index;
        }

        ulong[] cells = new ulong[BiomeMap.WordsFor((int)count)];
        foreach (ref ulong word in cells.AsSpan()) word = reader.ReadUInt64();
        return !reader.HasError && reader.RemainingBits < 8 && BiomeMap.Fits((int)count, cells) ? new SentBiomes(biomes, cells) : null;
    }

    private sealed class Handler(BiomeMaps maps, SessionTableRegistration table) : IChunkAttachmentHandler<SentBiomes>
    {
        [HotPath]
        public void Write(SentBiomes content, ref BitWriter writer) => BiomeAttachment.Write(content, ref writer);

        public SentBiomes? Read(ref BitReader reader) => BiomeAttachment.Read(ref reader);

        public void Load(NetworkConnection server, Grid terrain, ChunkCoordinate chunk, SentBiomes? content)
        {
            if (content is null)
            {
                maps.Set(terrain, chunk, null);
                return;
            }

            SessionTable? names = table.GetTable(server);
            MapBiome[] palette = [.. content.ServerBiomes.Select(b => names?.ToLocal(b) is >= 0 and int local ? maps.Biomes[local] : maps.Placeholder)];
            maps.Set(terrain, chunk, BiomeMap.TryCreate(palette, content.Cells));
        }
    }
}
