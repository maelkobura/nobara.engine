// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using ImGuiNET;
using Nobara.Core;
using Nobara.Debug;
using Nobara.Items;

namespace Nobara.Items.Renderer;

/// <summary>The debug window of the icons: the only place where nItems.Renderer uses nDebug, its optional dependency.</summary>
[UsesOptionalDependency("nobara.debug")]
internal sealed class ItemsDebug : IDisposable
{
    private readonly DebugWindow _window;

    /// <summary>Registers the window. Call it only when nDebug is active.</summary>
    public ItemsDebug(ModuleContext context, ItemVisuals visuals)
    {
        IDebugUi ui = context.Resolve<IDebugUi>();
        _window = ui.AddWindow(context, new DebugWindowOptions { Title = "Item icons", Open = false, Size = new Vector2(640, 420) }, new Content(ui, visuals));
    }

    /// <summary>Opens or closes the window, for tests.</summary>
    internal void SetOpen(bool open) => _window.IsOpen = open;

    public void Dispose() => _window.Dispose();

    private sealed class Content(IDebugUi ui, ItemVisuals visuals) : IDebugWindow
    {
        private const float Cell = 64;

        public void Draw(DebugWindow window)
        {
            ItemVisualStatistics statistics = visuals.Statistics;
            ImGui.Text($"Items: {visuals.Items.Count}   Looks made: {statistics.Meshes}");
            ImGui.Text($"Icons: {statistics.Icons} ready, {statistics.Pending} pending, {statistics.Drawn} drawn since the start, {statistics.IconArrays} arrays, {visuals.IconSize} px");
            ImGui.Separator();
            ImGui.BeginChild("icons");
            float spacing = ImGui.GetStyle().ItemSpacing.X;
            int columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + spacing) / (Cell + spacing)));
            for (int i = 0; i < visuals.Items.Count; i++)
            {
                if (i % columns != 0)
                {
                    ImGui.SameLine();
                }

                DrawCell(visuals.Items[i]);
            }

            ImGui.EndChild();
        }

        // An icon out of sight is not asked for: the window draws the icons it shows only.
        private void DrawCell(ItemType item)
        {
            var size = new Vector2(Cell);
            if (!ImGui.IsRectVisible(size))
            {
                ImGui.Dummy(size);
                return;
            }

            ItemIcon icon = visuals.GetIcon(item);
            ImGui.Image(ui.GetImage(icon.Texture, icon.Layer, premultiplied: true), size);
            if (ImGui.IsItemHovered())
            {
                ItemMesh mesh = visuals.GetMesh(item);
                ImGui.SetTooltip($"{item.ObjectId}\n{mesh.Look}, {mesh.Mesh?.IndexCount / 3 ?? 0} triangles\n{(icon.IsReady ? $"layer {icon.Layer}, drawn {icon.Version} times" : "pending")}");
            }
        }
    }
}
