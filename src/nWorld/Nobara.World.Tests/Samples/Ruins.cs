// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Voxel;

namespace Nobara.World.Tests.Samples;

// The code of the guide "Export and place a structure".
public static class Ruins
{
    public static BlockDataType<int> Coins { get; } = new(
        "example.ruins.coins",
        static (count, writer) =>
        {
            BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(4), count);
            writer.Advance(4);
        },
        static source => BinaryPrimitives.ReadInt32LittleEndian(source));

    public static StructureMarkerSubscription Initialize(ModuleContext context)
    {
        context.Resolve<IChunkSerialization>().Declare(context, Coins);
        return context.Resolve<IStructures>().SubscribeMarker(context, "example.ruins.chest", marker =>
        {
            DerivedRandom random = marker.Seed.CreateRandom();
            if (!marker.Terrain.Storage.TryGetChunk(VoxelCoordinates.ToChunk(marker.Block), out Chunk? chunk) || chunk is null) return;
            chunk.AttachBlockData(Coins, VoxelCoordinates.ToIndex(marker.Block), random.NextInt32(5, 20));
        });
    }

    public static Task<StructureLocation?> FindNearestAsync(ModuleContext context, BlockCoordinate position) =>
        context.Resolve<IStructures>().FindNearestAsync(DimensionId.Default, "structure:example.ruins.ruin", position, radius: 5000);
}
