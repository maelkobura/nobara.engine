// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Renderer;
using Nobara.Voxel;
using Nobara.Voxel.Renderer;

[assembly: ModuleEntry(typeof(Nobara.Fluid.Renderer.FluidRendererModule))]

namespace Nobara.Fluid.Renderer;

/// <summary>
/// The client extension of nFluid that draws the fluids: their surface, their
/// sides, and their flow go with the geometry of the chunks of
/// nVoxel.Renderer. It publishes no service.
/// </summary>
public sealed class FluidRendererModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.fluid.renderer";

    /// <summary>The free property of a fluid that asks for a color of the biome.</summary>
    internal const string BiomeTintProperty = "RenderBiomeTint";

    private FreeProperty? _biomeTint;
    private FluidMesher? _mesher;
    private FluidBiomes? _biomes;
    private LayerMesherRegistration? _registration;
    private TintRegistration? _tints;
    private IDisposable? _changes;

    /// <inheritdoc/>
    public void Register(ModuleContext context) => _biomeTint = context.Resources.DeclareProperty(BiomeTintProperty, PropertyType.String);

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        IFluidLayer layer = context.Resolve<IFluidLayer>();
        IVoxelMeshing meshing = context.Resolve<IVoxelMeshing>();
        if (context.IsModuleActive(FluidBiomes.WorldModuleId)) _biomes = UseBiomes(context, _biomeTint!, (grid, chunk) => _tints?.MarkChanged(grid, chunk));
        _mesher = new FluidMesher(context, layer.Channel, context.Resolve<IFluidRegistry>(), context.Resolve<IRenderResources>(), _biomes);
        _registration = meshing.RegisterLayerMesher(context, _mesher);
        _tints = meshing.RegisterTints(context, _mesher);
        _changes = layer.Subscribe(context, OnChanged);
    }

    /// <inheritdoc/>
    /// <remarks>nVoxel froze the shapes, and nFluid computed the capacities, when they started.</remarks>
    public void Start(ModuleContext context) =>
        _mesher!.Profiles = new FluidProfiles(context.Resolve<IBlockRegistry>(), context.Resolve<IShapeRegistry>(), context.Resolve<IFluidLayer>());

    /// <inheritdoc/>
    public void Release(ModuleContext context)
    {
        _changes?.Dispose();
        _biomes?.Dispose();
        _tints?.Dispose();
        _registration?.Dispose();
    }

    /// <inheritdoc/>
    public void OnDependencyDisabled(ModuleContext context, ModuleInfo dependency)
    {
        if (dependency.Id != FluidBiomes.WorldModuleId || _biomes is null) return;
        _biomes.Dispose();
        _biomes = null;
        _mesher!.DropBiomes();
        _tints?.Refresh();
    }

    // A method of its own, so that the types of nWorld load only when it runs.
    private static FluidBiomes UseBiomes(ModuleContext context, FreeProperty property, Action<Grid, ChunkCoordinate> changed) => WorldBiomes.Create(context, property, changed);

    // Once per chunk and per tick, with the changes that a player made to blocks first: the remesh is not urgent.
    private void OnChanged(in FluidChanges changes)
    {
        int minX = 31, minY = 31, minZ = 31, maxX = 0, maxY = 0, maxZ = 0;
        foreach (int index in changes)
        {
            (int x, int y, int z) = (index & 31, index >> 10, (index >> 5) & 31);
            (minX, maxX) = (Math.Min(minX, x), Math.Max(maxX, x));
            (minY, maxY) = (Math.Min(minY, y), Math.Max(maxY, y));
            (minZ, maxZ) = (Math.Min(minZ, z), Math.Max(maxZ, z));
        }

        if (minX <= maxX) _registration!.MarkChanged(changes.Grid, changes.Chunk.Coordinate, new LocalBlockCoordinate(minX, minY, minZ), new LocalBlockCoordinate(maxX, maxY, maxZ));
    }
}
