// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Graphics;
using Nobara.Items;
using Nobara.Renderer;

[assembly: ModuleEntry(typeof(Nobara.Items.Renderer.ItemsRendererModule))]

namespace Nobara.Items.Renderer;

/// <summary>
/// The module of the look of items: it publishes <see cref="IItemVisuals"/>,
/// and draws the icons at the insertion point of the user interface, before
/// the engines of user interface.
/// </summary>
public sealed class ItemsRendererModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.items.renderer";

    /// <summary>The rank of the pass of the icons at the insertion point of the user interface: before what shows them.</summary>
    public const int IconOrder = -1000;

    private ItemVisuals? _visuals;
    private IconCache? _icons;
    private RenderRegistration? _insertion;
    private RenderRegistration? _reload;
    private ItemsDebug? _debug;

    /// <summary>Gets the debug window, for tests.</summary>
    internal ItemsDebug? Debug => _debug;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _visuals = new ItemVisuals(context);
        context.Publish<IItemVisuals>(_visuals);
    }

    /// <inheritdoc/>
    public void Start(ModuleContext context)
    {
        IItemRegistry items = context.Resolve<IItemRegistry>();
        IRenderResources resources = context.Resolve<IRenderResources>();
        IRenderer renderer = context.Resolve<IRenderer>();
        var materials = new ItemMaterials(resources);
        _icons = new IconCache(
            context.Resolve<IGraphicsSystem>().Device,
            materials.Shader,
            (int)context.Settings.GetInt(ItemsRendererSettings.IconSize),
            (int)context.Settings.GetInt(ItemsRendererSettings.IconsPerFrame));
        BlockLooks? blocks = context.IsModuleActive("nobara.blocks") && context.IsModuleActive("nobara.voxel.renderer") ? new VoxelBlockLooks(context, items) : null;
        _visuals!.Start(items, resources, blocks, _icons, materials);
        _insertion = renderer.Insert(context, RenderInsertionPoints.Ui, _icons, IconOrder);
        if (context.DevelopmentMode)
        {
            _reload = renderer.AddExtractor(context, _visuals);
        }

        if (context.IsModuleActive("nobara.debug"))
        {
            _debug = new ItemsDebug(context, _visuals);
        }
    }

    /// <inheritdoc/>
    public void Stop(ModuleContext context)
    {
        _debug?.Dispose();
        _reload?.Dispose();
        _insertion?.Dispose();
        _visuals?.Stop();
    }

    /// <inheritdoc/>
    public void Release(ModuleContext context) => _icons?.Dispose();
}
