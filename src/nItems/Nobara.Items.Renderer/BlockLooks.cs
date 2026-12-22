// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Items;
using Nobara.Renderer;
using Nobara.Voxel.Renderer;

namespace Nobara.Items.Renderer;

/// <summary>A part of the geometry of a block, without the types of nVoxel.Renderer.</summary>
internal sealed record BlockLookPart(TextureLocation Texture, MaterialMode Mode, Vector3 Tint, ReadOnlyMemory<Vector3> Positions, ReadOnlyMemory<Vector3> Normals, ReadOnlyMemory<Vector2> TextureCoordinates, ReadOnlyMemory<uint> Indices);

/// <summary>Gives the geometry of the blocks that items place; one implementation, so that code without the optional modules never loads their types.</summary>
internal abstract class BlockLooks
{
    /// <summary>Gets a number that grows when a hot reload changes how blocks look.</summary>
    public abstract int Version { get; }

    /// <summary>Gets the state that an item places.</summary>
    public abstract bool TryGetState(ItemType item, out uint state);

    /// <summary>Gets the geometry of a state, from (0, 0, 0) to (1, 1, 1) for its cell.</summary>
    public abstract IReadOnlyList<BlockLookPart> Mesh(uint state);
}

/// <summary>The only place where nItems.Renderer uses nBlocks and nVoxel.Renderer, its optional dependencies.</summary>
[UsesOptionalDependency("nobara.blocks")]
[UsesOptionalDependency("nobara.voxel.renderer")]
internal sealed class VoxelBlockLooks : BlockLooks
{
    private readonly IVoxelMeshing _meshing;
    private readonly ItemComponentType<PlaceableBlock>? _placeable;

    /// <summary>Creates the bridge. Call it only when both modules are active, once the items are readable.</summary>
    public VoxelBlockLooks(ModuleContext context, IItemRegistry items)
    {
        _meshing = context.Resolve<IVoxelMeshing>();
        _placeable = items.TryGetComponentType(PlaceableBlock.ComponentName, out ItemComponentType? type) ? type as ItemComponentType<PlaceableBlock> : null;
    }

    public override int Version => _meshing.VisualVersion;

    public override bool TryGetState(ItemType item, out uint state)
    {
        if (_placeable is not null && item.Components.TryGet(_placeable, out PlaceableBlock? block))
        {
            state = block.State;
            return true;
        }

        state = 0;
        return false;
    }

    public override IReadOnlyList<BlockLookPart> Mesh(uint state) =>
    [
        .. _meshing.MeshBlock(state).Select(p => new BlockLookPart(
            p.Texture,
            p.Category switch
            {
                ChunkCategory.Transparent => MaterialMode.Transparent,
                ChunkCategory.Cutout => MaterialMode.Cutout,
                _ => MaterialMode.Opaque,
            },
            p.Tint,
            p.Positions,
            p.Normals,
            p.TextureCoordinates,
            p.Indices)),
    ];
}
