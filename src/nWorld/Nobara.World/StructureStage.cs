// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>Places the part of the structures that is in a chunk.</summary>
internal sealed class StructureStage(StructurePlanner planner) : IGenerationStage
{
    [HotPath]
    public void Run(in StageChunk chunk)
    {
        Span<uint> blocks = chunk.Blocks;
        foreach (StructurePlan plan in planner.Find(BlockBox.Of(chunk.Coordinate)))
        {
            foreach (PlannedPiece piece in plan.Pieces) piece.Variant?.Template.Place(piece.Corner, piece.Turns, chunk.Coordinate, blocks);
        }
    }
}

/// <summary>What a chunk that was generated has of the structures besides its blocks.</summary>
/// <param name="Plans">The structures.</param>
/// <param name="Markers">The markers whose block is there.</param>
internal sealed record DeliveredStructures(StructurePlan[] Plans, List<StructureMarker> Markers)
{
    /// <summary>
    /// Finds what a finished chunk needs besides its blocks, and adds the
    /// block data to it. A block that a later stage replaced loses its data
    /// and its marker.
    /// </summary>
    /// <returns><see langword="null"/> for a chunk without a structure.</returns>
    public static DeliveredStructures? Take(StructurePlanner planner, Grid terrain, ChunkCoordinate chunk, ChunkContent content)
    {
        var bounds = BlockBox.Of(chunk);
        StructurePlan[] plans = planner.Find(bounds);
        if (plans.Length == 0) return null;
        var markers = new List<StructureMarker>();
        foreach (StructurePlan plan in plans)
        {
            for (int i = 0; i < plan.Pieces.Length; i++)
            {
                PlannedPiece piece = plan.Pieces[i];
                if (piece.Variant is not { } variant || !piece.Box.Meets(bounds)) continue;
                StructureTemplate template = variant.Template;
                foreach (TemplateData data in template.Data)
                {
                    if (!TryFind(piece, template, data.X, data.Y, data.Z, chunk, out BlockCoordinate block)) continue;
                    int index = VoxelCoordinates.ToIndex(block);
                    if (!template.TryGetState(data.X, data.Y, data.Z, piece.Turns, out uint state) || content.States[index] != state) continue;
                    content.AddBlockData(data.Type, index, BlockRotation.RotateData(data.Type, data.Type.Deserialize(data.Bytes.Span), piece.Turns));
                }

                for (int m = 0; m < variant.Markers.Length; m++)
                {
                    Schemas.StructureMarker marker = variant.Markers[m];
                    if (marker.X >= template.SizeX || marker.Y >= template.SizeY || marker.Z >= template.SizeZ) continue;
                    if (!TryFind(piece, template, marker.X, marker.Y, marker.Z, chunk, out BlockCoordinate block)) continue;
                    uint found = content.States[VoxelCoordinates.ToIndex(block)];
                    if (template.TryGetState(marker.X, marker.Y, marker.Z, piece.Turns, out uint state) && found != state) continue;
                    markers.Add(new StructureMarker(marker.Name, terrain, block, found, piece.Turns, plan.Seed.Derive((ulong)i).Derive((ulong)m), new StructureLocation(plan)));
                }
            }
        }

        return new DeliveredStructures(plans, markers);
    }

    private static bool TryFind(PlannedPiece piece, StructureTemplate template, int x, int y, int z, ChunkCoordinate chunk, out BlockCoordinate block)
    {
        (int turnedX, int turnedZ) = template.Turn(x, z, piece.Turns);
        block = new BlockCoordinate(piece.Corner.X + turnedX, piece.Corner.Y + y, piece.Corner.Z + turnedZ);
        return VoxelCoordinates.ToChunk(block) == chunk;
    }
}
