// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Context;
using Nobara.Core;
using Nobara.Renderer;

[assembly: ModuleEntry(typeof(Nobara.Voxel.Renderer.VoxelRendererModule))]

namespace Nobara.Voxel.Renderer;

/// <summary>
/// The client extension of nVoxel that meshes chunks: it turns the blocks of
/// every grid into the chunk geometry of nRenderer, lit by nLighting when it
/// is active.
/// </summary>
public sealed class VoxelRendererModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.voxel.renderer";

    private ChunkRemesher? _remesher;
    private VisualProperties? _properties;
    private RenderRegistration? _extractor;
    private RenderRegistration? _reload;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _properties = new VisualProperties(context);
        _remesher = new ChunkRemesher(context);
        context.Publish<IVoxelMeshing>(_remesher);
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        _remesher!.Initialize(
            context.Resolve<IBlockRegistry>(),
            context.Resolve<IVoxelWorlds>(),
            context.Resolve<IChunkLoading>(),
            context.Resolve<IVoxelBatches>(),
            context.Resolve<IWorldSessions>(),
            context.Resolve<IShapeRegistry>(),
            context.Resolve<IMultiBlockRegistry>());
        if (context.IsModuleActive(LightingBridge.LightingModuleId))
        {
            _remesher.Lighting = UseLighting(context, _remesher);
        }
    }

    /// <inheritdoc/>
    public void Start(ModuleContext context)
    {
        IRenderer renderer = context.Resolve<IRenderer>();
        IBlockRegistry blocks = context.Resolve<IBlockRegistry>();
        IShapeRegistry shapes = context.Resolve<IShapeRegistry>();
        IMultiBlockRegistry multiBlocks = context.Resolve<IMultiBlockRegistry>();
        IRenderResources resources = context.Resolve<IRenderResources>();
        BlockVisuals Build() => _remesher!.Tints.Build(palette => BlockVisualBuilder.Build(context, blocks, shapes, multiBlocks, resources, _properties!, _remesher.Meshers, palette));

        BlockVisuals visuals = Build();
        renderer.Chunks.SetTints(visuals.Tints);
        _remesher!.Start(visuals);

        // Before the remesher, so that a reload is remeshed in its frame.
        _reload = renderer.AddExtractor(context, new VisualReload(context, blocks, resources, _remesher, Build, watchResources: context.DevelopmentMode));
        _extractor = renderer.AddExtractor(context, _remesher);
    }

    /// <inheritdoc/>
    public void Stop(ModuleContext context)
    {
        _reload?.Dispose();
        _reload = null;
        _extractor?.Dispose();
        _extractor = null;
        _remesher?.Lighting?.Dispose();
    }

    // A method of its own, so that the types of nLighting load only when it runs.
    private static MeshLighting? UseLighting(ModuleContext context, ChunkRemesher remesher) =>
        LightingBridge.Create(context, remesher.OnLightChanged);
}
