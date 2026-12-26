// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using ImGuiNET;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Debug;
using Nobara.Game;
using Nobara.Graphics;
using Nobara.Renderer;
using Nobara.Voxel;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>The debug window that exports a structure template: two corners, the box drawn in the world, and a name.</summary>
[UsesOptionalDependency(DebugModuleId)]
[UsesOptionalDependency(RendererModuleId)]
[UsesOptionalDependency(GraphicsModuleId)]
internal sealed class TemplateExportWindow : IDisposable
{
    /// <summary>The identifier of nDebug.</summary>
    public const string DebugModuleId = "nobara.debug";

    /// <summary>The identifier of nRenderer, which gives the camera and draws the box.</summary>
    public const string RendererModuleId = "nobara.renderer";

    /// <summary>The identifier of nGraphics, whose colors the drawing uses.</summary>
    public const string GraphicsModuleId = "nobara.graphics";

    private const float Reach = 128;
    private static readonly ColorF BoxColor = new(0.2f, 0.9f, 1, 1);

    // Dear ImGui writes the three coordinates at once.
    private readonly int[] _first = new int[3];
    private readonly int[] _second = new int[3];

    private readonly TemplateExportLink? _link;
    private readonly IVoxelWorlds _worlds;
    private readonly IVoxelQueries _queries;
    private IRenderer? _renderer;
    private IDebugDraw? _draw;
    private DebugWindow? _window;
    private string _name = "structure";
    private string _unchanged = string.Empty;
    private bool _isAsked;
    private bool _isSent;

    private TemplateExportWindow(ModuleContext context, TemplateExportLink? link) => (_link, _worlds, _queries) = (link, context.Resolve<IVoxelWorlds>(), context.Resolve<IVoxelQueries>());

    /// <summary>Registers the window. Call it only when nDebug is active.</summary>
    /// <param name="context">The context of nWorld.</param>
    /// <param name="link">What asks the server, or <see langword="null"/> without nNetwork.</param>
    /// <param name="hasRenderer">Whether nRenderer is active, for the camera and the drawing in the world.</param>
    /// <returns>The window, which the module disposes when it is released; <see langword="null"/> without the service of nDebug.</returns>
    public static TemplateExportWindow? Add(ModuleContext context, TemplateExportLink? link, bool hasRenderer)
    {
        if (!context.TryResolve(out IDebugUi? debug)) return null;
        var window = new TemplateExportWindow(context, link);
        if (hasRenderer && context.TryResolve(out IRenderer? renderer)) window._renderer = renderer;
        if (hasRenderer && context.TryResolve(out IDebugDraw? draw) && draw.IsEnabled) window._draw = draw;
        window._window = debug.AddWindow(context, new DebugWindowOptions { Title = "Structure export", Open = false }, new Content(window));
        return window;
    }

    /// <summary>Stops the use of nRenderer, once it is disabled.</summary>
    public void DropDrawing() => (_renderer, _draw) = (null, null);

    /// <summary>Removes the window.</summary>
    public void Dispose() => _window?.Dispose();

    private void Draw()
    {
        if (_link is null)
        {
            ImGui.TextDisabled("The server writes the file: the window needs nNetwork to ask it.");
            return;
        }

        ImGui.InputInt3("First corner", ref _first[0]);
        if (_renderer is not null && ImGui.Button("Block in view##first") && TryAim(out BlockCoordinate first)) (_first[0], _first[1], _first[2]) = (first.X, first.Y, first.Z);
        ImGui.InputInt3("Second corner", ref _second[0]);
        if (_renderer is not null && ImGui.Button("Block in view##second") && TryAim(out BlockCoordinate second)) (_second[0], _second[1], _second[2]) = (second.X, second.Y, second.Z);
        (long x, long y, long z) = (Math.Abs((long)_first[0] - _second[0]) + 1, Math.Abs((long)_first[1] - _second[1]) + 1, Math.Abs((long)_first[2] - _second[2]) + 1);
        ImGui.TextUnformatted(FormattableString.Invariant($"{x} × {y} × {z} blocks"));
        DrawBox(x, y, z);

        ImGui.InputText("Name", ref _name, 64);
        ImGui.InputText("Leaves the world as it is", ref _unchanged, 256);
        ImGui.TextDisabled("A block, such as block:nobara.air, or nothing: the air then digs.");
        if (ImGui.Button("Export"))
        {
            _isAsked = true;
            _isSent = _link.Ask(new TemplateExportRequest
            {
                FirstX = _first[0],
                FirstY = _first[1],
                FirstZ = _first[2],
                SecondX = _second[0],
                SecondY = _second[1],
                SecondZ = _second[2],
                Name = _name,
                Unchanged = _unchanged,
            });
        }

        if (!_isAsked) return;
        ImGui.Separator();
        if (!_isSent) ImGui.TextDisabled("Not connected to a server.");
        else if (_link.Last is not { } reply) ImGui.TextDisabled("No answer yet: only a server in development mode gives one.");
        else ShowReply(reply);
    }

    private static void ShowReply(TemplateExportReply reply)
    {
        if (reply.Path.Length > 0) ImGui.TextWrapped("Written: " + Escape(reply.Path));
        foreach (string problem in reply.Problems) ImGui.TextWrapped("Problem: " + Escape(problem));
        foreach (string warning in reply.Warnings) ImGui.TextWrapped("Warning: " + Escape(warning));

        // Dear ImGui reads a wrapped text as a format.
        static string Escape(string text) => text.Replace("%", "%%", StringComparison.Ordinal);
    }

    private void DrawBox(long x, long y, long z)
    {
        if (_draw is null || Math.Max(x, Math.Max(y, z)) > StructureTemplate.MaxSize) return;
        var half = new Vector3(x / 2f, y / 2f, z / 2f);
        WorldPosition corner = WorldPosition.FromBlocks(Math.Min(_first[0], _second[0]), Math.Min(_first[1], _second[1]), Math.Min(_first[2], _second[2]));
        _draw.Box(corner.Offset(half), half + new Vector3(0.01f), BoxColor);
    }

    // The client has the chunks of one dimension: the one of the player.
    private bool TryAim(out BlockCoordinate block)
    {
        block = default;
        if (_renderer is null) return false;
        Camera camera = _renderer.MainView.Camera;

        // Its rotation of -Z, in basic operations: the rules of generation hold for the whole assembly.
        Quaternion q = camera.Rotation;
        var direction = new Vector3(-2 * ((q.X * q.Z) + (q.W * q.Y)), -2 * ((q.Y * q.Z) - (q.W * q.X)), (2 * ((q.X * q.X) + (q.Y * q.Y))) - 1);
        foreach (DimensionId dimension in _worlds.Dimensions)
        {
            if (!_queries.Raycast(dimension, camera.Position, direction, Reach, out VoxelRayHit hit) || hit.Kind != VoxelHitKind.Block || !hit.Grid.IsTerrain) continue;
            block = hit.Position;
            return true;
        }

        return false;
    }

    // Only the isolation class creates it, so the types of nDebug load only when nDebug is active.
    private sealed class Content(TemplateExportWindow owner) : IDebugWindow
    {
        public void Draw(DebugWindow window) => owner.Draw();
    }
}
