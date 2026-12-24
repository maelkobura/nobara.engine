// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using ImGuiNET;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Debug;
using Nobara.Renderer;

namespace Nobara.Items.Renderer.Tests.Samples;

/// <summary>Shows an item in the world, at a place that does not move.</summary>
internal sealed class Pedestal(IItemVisuals visuals, ItemType item, WorldTransform place) : IRenderExtractor
{
    private RenderObjectId _object;
    private int _version;

    public void Extract(RenderExtraction extraction)
    {
        ItemMesh look = visuals.GetMesh(item);
        if (look.Mesh is not { } mesh)
        {
            if (_object.IsValid)
            {
                extraction.World.Destroy(_object);
                _object = default;
            }

            return;
        }

        if (!_object.IsValid)
        {
            _object = extraction.World.Create(new RenderObjectDescription(mesh, place));
        }
        else if (_version != look.Version)
        {
            extraction.World.SetMesh(_object, mesh);
        }

        _version = look.Version;
    }
}

/// <summary>The module of the shop, reduced to its pedestal.</summary>
internal sealed class ShopModule : IModule
{
    private RenderRegistration? _registration;

    public void Start(ModuleContext context)
    {
        ItemType item = context.Resolve<IItemRegistry>().Get("item:example.pack.apple");
        IItemVisuals visuals = context.Resolve<IItemVisuals>();
        var place = WorldTransform.At(WorldPosition.FromBlocks(0, 0, -2));
        _registration = context.Resolve<IRenderer>().AddExtractor(context, new Pedestal(visuals, item, place));
    }

    public void Stop(ModuleContext context) => _registration?.Dispose();
}

/// <summary>Shows the icons of items in a window, where a click selects one, which turns.</summary>
internal sealed class CounterWindow(IDebugUi ui, IItemVisuals visuals, IReadOnlyList<ItemType> items) : IDebugWindow, IDisposable
{
    private const float RadiansPerSecond = 1.5f;
    private TurningItemIcon? _selected;

    public void Select(ItemType item)
    {
        _selected ??= visuals.CreateTurningIcon(item);
        _selected.Item = item;
        _selected.Angle = 0;
    }

    public void Draw(DebugWindow window)
    {
        foreach (ItemType item in items)
        {
            nint image;
            if (_selected?.Item == item)
            {
                _selected.Angle = (_selected.Angle + (RadiansPerSecond * ImGui.GetIO().DeltaTime)) % MathF.Tau;
                image = ui.GetImage(_selected.Texture, _selected.Layer, premultiplied: true);
            }
            else
            {
                ItemIcon icon = visuals.GetIcon(item);
                image = ui.GetImage(icon.Texture, icon.Layer, premultiplied: true);
            }

            ImGui.Image(image, new Vector2(visuals.IconSize));
            if (ImGui.IsItemClicked())
            {
                Select(item);
            }
        }
    }

    public void Dispose() => _selected?.Dispose();
}

/// <summary>Shows the icons of items in a window, with their names.</summary>
internal sealed class ShelfWindow(IDebugUi ui, IItemVisuals visuals, IReadOnlyList<ItemType> items) : IDebugWindow
{
    public void Draw(DebugWindow window)
    {
        foreach (ItemType item in items)
        {
            ItemIcon icon = visuals.GetIcon(item);
            ImGui.Image(ui.GetImage(icon.Texture, icon.Layer, premultiplied: true), new Vector2(visuals.IconSize));
            ImGui.SameLine();
            ImGui.Text(item.DisplayName);
        }
    }
}
