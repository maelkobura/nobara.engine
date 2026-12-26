// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Renderer;

namespace Nobara.Voxel.Renderer;

/// <summary>
/// Builds the visual of blocks again when a module changes the tints that it
/// asks for, and, in development mode, once a hot reload changed the blocks,
/// the meshes, or the materials that it was built from.
/// </summary>
/// <remarks>
/// nBlocks and nRenderer apply a reload in place and notify nobody: at each
/// frame, the resource of each block and the versions of the meshes and of the
/// materials are compared with those of the last build. Textures keep their place: they need nothing.
/// </remarks>
internal sealed class VisualReload(ModuleContext context, IBlockRegistry blocks, IRenderResources resources, ChunkRemesher remesher, Func<BlockVisuals> build, bool watchResources) : IRenderExtractor
{
    private readonly ResourceData[] _blocks = [.. blocks.Types.Select(t => t.Data)];
    private long _models = ModelVersions(resources);

    public void Extract(RenderExtraction extraction)
    {
        if (!(watchResources && HaveResourcesChanged()) && !remesher.Tints.NeedsRefresh)
        {
            return;
        }

        try
        {
            BlockVisuals visuals = build();
            extraction.Chunks.SetTints(visuals.Tints);
            remesher.Replace(visuals);
        }
        catch (Exception exception) when (exception is BlockVisualException or BlockLoadException)
        {
            context.Logger.Warning($"Hot reload: blocks keep their previous look. {exception.Message}");
        }
    }

    private bool HaveResourcesChanged()
    {
        long models = ModelVersions(resources);
        bool changed = models != _models;
        _models = models;
        IReadOnlyList<BlockType> types = blocks.Types;
        for (int i = 0; i < _blocks.Length; i++)
        {
            ResourceData data = types[i].Data;
            if (!ReferenceEquals(data, _blocks[i]))
            {
                _blocks[i] = data;
                changed = true;
            }
        }

        return changed;
    }

    // Counts the objects too: a reload may add one.
    private static long ModelVersions(IRenderResources resources)
    {
        IReadOnlyList<RenderMesh> meshes = resources.Meshes;
        IReadOnlyList<RenderMaterial> materials = resources.Materials;
        long sum = meshes.Count + materials.Count;
        for (int i = 0; i < meshes.Count; i++)
        {
            sum += meshes[i].Version;
        }

        for (int i = 0; i < materials.Count; i++)
        {
            sum += materials[i].Version;
        }

        return sum;
    }
}
