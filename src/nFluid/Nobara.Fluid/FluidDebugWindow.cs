// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using ImGuiNET;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Debug;
using Nobara.Graphics;
using Nobara.Renderer;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>
/// The only place where nFluid uses nDebug, nRenderer, and nGraphics, its
/// optional dependencies: the "Fluids" tool window, which shows the cells that
/// the server simulates, its budget, its delay, and its volumes, and, when nRenderer is
/// present, the drawing of the amounts and of the directions around the player.
/// </summary>
[UsesOptionalDependency(DebugModuleId)]
[UsesOptionalDependency(RendererModuleId)]
[UsesOptionalDependency(GraphicsModuleId)]
internal sealed class FluidDebugWindow : IDisposable
{
    /// <summary>The identifier of nDebug.</summary>
    public const string DebugModuleId = "nobara.debug";

    /// <summary>The identifier of nRenderer, whose debug drawing the window uses.</summary>
    public const string RendererModuleId = "nobara.renderer";

    /// <summary>The identifier of nGraphics, whose colors the drawing uses.</summary>
    public const string GraphicsModuleId = "nobara.graphics";

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);
    private static readonly ColorF ActiveColor = new(1, 0.9f, 0.2f, 1);
    private static readonly ColorF WaitingColor = new(1, 0.3f, 0.3f, 1);
    private static readonly ColorF FixedColor = new(1, 1, 1, 1);

    private readonly FluidInspection? _inspection;
    private readonly IFluidRegistry _fluids;
    private IDebugDraw? _draw;
    private DebugWindow? _window;
    private long _asked;
    private bool _isConnected;
    private bool _drawAmounts;
    private bool _drawDirections;

    private FluidDebugWindow(FluidInspection? inspection, IFluidRegistry fluids, IDebugDraw? draw) => (_inspection, _fluids, _draw) = (inspection, fluids, draw);

    /// <summary>Registers the window. Call it only when nDebug is active.</summary>
    /// <param name="context">The context of nFluid.</param>
    /// <param name="inspection">What asks the server, or <see langword="null"/> without nNetwork.</param>
    /// <param name="fluids">The fluids.</param>
    /// <param name="hasRenderer">Whether nRenderer is active, for the drawing in the world.</param>
    /// <returns>The window, which the module disposes when it is released; <see langword="null"/> without the service of nDebug.</returns>
    public static FluidDebugWindow? Add(ModuleContext context, FluidInspection? inspection, IFluidRegistry fluids, bool hasRenderer)
    {
        if (!context.TryResolve(out IDebugUi? debug)) return null;
        IDebugDraw? draw = hasRenderer && context.TryResolve(out IDebugDraw? found) && found.IsEnabled ? found : null;
        var window = new FluidDebugWindow(inspection, fluids, draw);
        window._window = debug.AddWindow(context, new DebugWindowOptions { Title = "Fluids", Open = false }, new Content(window));
        return window;
    }

    /// <summary>Draws the cells of a report in the world.</summary>
    private static void DrawCells(IDebugDraw draw, FluidReport report, IFluidRegistry fluids, bool amounts, bool directions)
    {
        foreach (ReportedCell cell in report.Cells)
        {
            float height = cell.Cell.Amount / 255f;
            ColorF color = cell.State switch
            {
                FlowState.Active => ActiveColor,
                FlowState.Waiting => WaitingColor,
                _ when cell.Cell.IsSource || cell.Cell.IsReservoir => FixedColor,
                _ => ColorOf(fluids.Get(cell.Cell)),
            };
            WorldPosition corner = WorldPosition.FromBlocks(cell.Position.X, cell.Position.Y, cell.Position.Z);
            if (amounts) draw.Box(corner.Offset(new Vector3(0.5f, height / 2, 0.5f)), new Vector3(0.45f, height / 2, 0.45f), color);
            if (!directions) continue;
            WorldPosition middle = corner.Offset(new Vector3(0.5f, height, 0.5f));
            for (int face = 0; face < 6; face++)
            {
                if ((cell.Directions & (1 << face)) != 0) draw.Line(middle, middle.Offset(StepOf((BlockFace)face) * 0.45f), color);
            }
        }
    }

    /// <summary>Stops the drawing in the world, once nRenderer is disabled.</summary>
    public void DropDrawing() => _draw = null;

    /// <summary>Removes the window.</summary>
    public void Dispose() => _window?.Dispose();

    private static ColorF ColorOf(Fluid? fluid) => fluid is null ? FixedColor : new ColorF(fluid.Color.R / 255f, fluid.Color.G / 255f, fluid.Color.B / 255f, 1);

    private static Vector3 StepOf(BlockFace face) => face switch
    {
        BlockFace.North => -Vector3.UnitZ,
        BlockFace.East => Vector3.UnitX,
        BlockFace.South => Vector3.UnitZ,
        BlockFace.West => -Vector3.UnitX,
        BlockFace.Up => Vector3.UnitY,
        _ => -Vector3.UnitY,
    };

    private static void Text(FormattableString text) => ImGui.TextUnformatted(text.ToString(CultureInfo.InvariantCulture));

    private void Draw()
    {
        if (_inspection is null)
        {
            ImGui.TextDisabled("The fluids run on the server: the window needs nNetwork to ask it.");
            return;
        }

        if (_asked == 0 || Stopwatch.GetElapsedTime(_asked) >= Interval)
        {
            _asked = Stopwatch.GetTimestamp();
            _isConnected = _inspection.Ask(_draw is not null && (_drawAmounts || _drawDirections));
        }

        if (_inspection.Last is not { } report)
        {
            ImGui.TextDisabled(_isConnected ? "No answer: only a server in development mode gives one." : "Not connected to a server.");
            return;
        }

        (FluidActivity activity, FluidBacklog backlog) = (report.Activity, report.Backlog);
        Text($"Active: {activity.ActiveCells:N0} cells in {activity.Chunks:N0} chunks");
        Text($"Waiting for a chunk to load: {activity.WaitingCells:N0} cells");
        Text($"Budget: {backlog.LastTickOperations:N0} of {backlog.Budget:N0} operations in the busiest of the last ticks, {backlog.LastTickDuration.TotalMilliseconds:F2} ms");
        Text($"Late: {backlog.Cells:N0} cells in {backlog.Chunks:N0} chunks, oldest {backlog.OldestTicks:N0} ticks");
        ImGui.Separator();
        Text($"Volume in memory: {report.Volume / (double)FluidCell.Full:N1} blocks");
        Text($"Residue removed: {report.Balance.Residue / (double)FluidCell.Full:N1} blocks. Lost to blocks placed: {report.Balance.Lost / (double)FluidCell.Full:N1}");
        Text($"Reservoirs: {report.Reservoirs:N0} cells, {report.Balance.FromReservoirs / (double)FluidCell.Full:N1} blocks given, {report.Balance.ToReservoirs / (double)FluidCell.Full:N1} taken");
        Text($"Reactions: {report.Balance.ToReactions / (double)FluidCell.Full:N1} blocks of volume taken, {report.Balance.FromReactions / (double)FluidCell.Full:N1} made");
        if (report.Chunks.Count > 0 && ImGui.CollapsingHeader("Most active chunks", ImGuiTreeNodeFlags.DefaultOpen))
        {
            foreach (ReportedChunk chunk in report.Chunks) Text($"{chunk.Chunk.X} {chunk.Chunk.Y} {chunk.Chunk.Z}: {chunk.ActiveCells:N0} cells");
        }

        if (_draw is null) return;
        ImGui.Separator();
        ImGui.Checkbox("Draw the amounts", ref _drawAmounts);
        ImGui.Checkbox("Draw the directions", ref _drawDirections);
        ImGui.TextDisabled("Yellow: active. Red: waiting. White: source or reservoir.");
        if (report.Cells.Count > 0) Text($"Around the player: {report.Cells.Count:N0} cells, {report.Cells.Count(c => c.Cell.IsSource):N0} sources, {report.Cells.Count(c => c.Cell.IsReservoir):N0} of a reservoir");
        DrawCells(_draw, report, _fluids, _drawAmounts, _drawDirections);
    }

    // Only the isolation class creates it, so the types of nDebug load only when nDebug is active.
    private sealed class Content(FluidDebugWindow owner) : IDebugWindow
    {
        public void Draw(DebugWindow window) => owner.Draw();
    }
}
