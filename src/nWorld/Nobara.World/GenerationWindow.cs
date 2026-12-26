// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Numerics;
using ImGuiNET;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Debug;
using Nobara.Renderer;
using Nobara.Voxel;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>The debug window of the generation: a map of the biomes and of the axes, the chunks being generated, the time of each stage, and the check of a chunk.</summary>
[UsesOptionalDependency(TemplateExportWindow.DebugModuleId)]
[UsesOptionalDependency(TemplateExportWindow.RendererModuleId)]
[UsesOptionalDependency(TemplateExportWindow.GraphicsModuleId)]
internal sealed class GenerationWindow : IDisposable
{
    private const int Points = GenerationPicture.Size;
    private const uint White = 0xFFFFFFFF;
    private const uint Grey = 0xFF303030;
    private const uint Red = 0xFF3030F0;

    private readonly GenerationViewLink? _link;

    // Dear ImGui writes the coordinates at once.
    private readonly int[] _middle = new int[3];
    private readonly int[] _chunk = new int[3];
    private readonly uint[] _colors = new uint[Points * Points];
    private IRenderer? _renderer;
    private DebugWindow? _window;
    private GenerationViewPicture? _painted;
    private bool _followsPlayer = true;
    private bool _isVertical;
    private bool _showsStructures = true;
    private bool _showsChunks = true;
    private int _stepPower = 2;
    private int _layer;
    private bool _isAsked;
    private bool _isSent;

    private GenerationWindow(GenerationViewLink? link) => _link = link;

    /// <summary>Registers the window. Call it only when nDebug is active.</summary>
    /// <param name="context">The context of nWorld.</param>
    /// <param name="link">What the server tells, or <see langword="null"/> without nNetwork.</param>
    /// <param name="hasRenderer">Whether nRenderer is active, for the place of the camera.</param>
    /// <returns>The window, which the module disposes when it is released; <see langword="null"/> without the service of nDebug.</returns>
    public static GenerationWindow? Add(ModuleContext context, GenerationViewLink? link, bool hasRenderer)
    {
        if (!context.TryResolve(out IDebugUi? debug)) return null;
        var window = new GenerationWindow(link);
        if (hasRenderer && context.TryResolve(out IRenderer? renderer)) window._renderer = renderer;
        window._window = debug.AddWindow(context, new DebugWindowOptions { Title = "Generation", Open = false }, new Content(window));
        return window;
    }

    /// <summary>Stops the use of nRenderer, once it is disabled.</summary>
    public void DropDrawing() => _renderer = null;

    /// <summary>Removes the window.</summary>
    public void Dispose() => _window?.Dispose();

    // Only an open window draws: the server hears nothing from a closed one.
    private void Draw()
    {
        if (_link is null)
        {
            ImGui.TextDisabled("The server generates: the window needs nNetwork to ask it.");
            return;
        }

        DrawSettings(_link.Status);
        if (!_link.Watch(GetWatch(), ImGui.GetIO().DeltaTime))
        {
            ImGui.TextDisabled("Not connected to a server.");
            return;
        }

        if (_link.Status is not { } status)
        {
            ImGui.TextDisabled("No answer yet: only a server in development mode gives one.");
            return;
        }

        if (status.Problem.Length > 0) ShowText(status.Problem);
        DrawMap(status, _link.Picture);
        DrawStatus(status);
        DrawStages(status);
        DrawAreas(status);
        DrawCheck(_link);
    }

    private void DrawSettings(GenerationViewStatus? status)
    {
        ImGui.Checkbox("Follow the player", ref _followsPlayer);
        ImGui.SameLine();
        ImGui.Checkbox("Vertical cut", ref _isVertical);
        ImGui.SameLine();
        ImGui.Checkbox("Structures", ref _showsStructures);
        ImGui.SameLine();
        ImGui.Checkbox("Chunks", ref _showsChunks);
        if (!_followsPlayer)
        {
            ImGui.InputInt3("Middle", ref _middle[0]);
            if (_renderer is not null && ImGui.Button("Camera")) (_middle[0], _middle[1], _middle[2]) = GetCamera(_renderer);
        }

        ImGui.SliderInt("Scale", ref _stepPower, 0, 8, FormattableString.Invariant($"{1 << _stepPower} blocks for each point"));
        string[] layers = ["Biomes", .. (status?.Axes ?? []).Select(a => a.Name)];
        _layer = Math.Min(_layer, layers.Length - 1);
        ImGui.Combo("Show", ref _layer, layers, layers.Length);
    }

    private GenerationViewWatch GetWatch()
    {
        var watch = new GenerationViewWatch { Vertical = _isVertical, Step = 1u << _stepPower, Layer = (uint)_layer };
        if (!_followsPlayer) watch.Middle = new GenerationViewBlock { X = _middle[0], Y = _middle[1], Z = _middle[2] };
        return watch;
    }

    private void DrawMap(GenerationViewStatus status, GenerationViewPicture? picture)
    {
        if (picture?.Corner is null || picture.Points.Length != Points * Points || picture.Step == 0)
        {
            ImGui.TextDisabled(picture is { Problem.Length: > 0 } ? picture.Problem : "The map is being drawn.");
            return;
        }

        if (picture.Problem.Length > 0) ShowText(picture.Problem);
        if (!ReferenceEquals(picture, _painted)) Paint(picture);
        float cell = Math.Max(2, MathF.Floor(ImGui.GetContentRegionAvail().X / Points));
        cell = Math.Min(cell, 6);
        Vector2 origin = ImGui.GetCursorScreenPos();
        var size = new Vector2(cell * Points);
        ImGui.InvisibleButton("map", size);
        bool isHovered = ImGui.IsItemHovered();
        ImDrawListPtr list = ImGui.GetWindowDrawList();
        list.PushClipRect(origin, origin + size, true);

        // The points of one color that follow each other make one rectangle.
        for (int v = 0; v < Points; v++)
        {
            for (int start = 0, u = 1; u <= Points; u++)
            {
                if (u < Points && _colors[(v * Points) + u] == _colors[(v * Points) + start]) continue;
                list.AddRectFilled(origin + (new Vector2(start, v) * cell), origin + (new Vector2(u, v + 1) * cell), _colors[(v * Points) + start]);
                start = u;
            }
        }

        var map = new Map(picture, origin, cell);
        if (_showsChunks && status.Vertical == picture.Vertical) DrawChunks(list, map, status);
        if (_showsStructures) DrawBoxes(list, map, picture);
        if (status.Player is { } player)
        {
            Vector2 place = map.ToScreen(player.X, picture.Vertical ? player.Y : player.Z);
            list.AddCircleFilled(place, 4, White);
            list.AddCircle(place, 5, 0xFF000000);
        }

        list.PopClipRect();
        if (isHovered) ShowPoint(map, picture);
        DrawLegend(picture);
    }

    private void Paint(GenerationViewPicture picture)
    {
        uint[] biomes = [.. picture.Biomes.Select(GetColor)];
        ReadOnlySpan<byte> points = picture.Points.Span;
        for (int i = 0; i < _colors.Length; i++)
        {
            byte point = points[i];
            if (point == GenerationPicture.Nothing) _colors[i] = Grey;
            else if (picture.Layer > 0) _colors[i] = 0xFF000000 | ((uint)point * 0x010101);
            else _colors[i] = point < biomes.Length ? biomes[point] : Grey;
        }

        _painted = picture;
    }

    private static void DrawChunks(ImDrawListPtr list, in Map map, GenerationViewStatus status)
    {
        const int Side = GenerationObserver.Side;
        if (status.Middle is not { } middle || status.Chunks.Length != Side * Side) return;
        ReadOnlySpan<byte> chunks = status.Chunks.Span;
        for (int i = 0; i < chunks.Length; i++)
        {
            byte state = chunks[i];
            if (state == 0) continue;
            long x = (long)(middle.X + (i % Side) - GenerationObserver.Radius) * VoxelCoordinates.ChunkSize;
            int along = (i / Side) - GenerationObserver.Radius;
            long v = (long)(status.Vertical ? middle.Y - along : middle.Z + along) * VoxelCoordinates.ChunkSize;
            (Vector2 a, Vector2 b) = map.ToScreen(x, v, x + VoxelCoordinates.ChunkSize, v + VoxelCoordinates.ChunkSize);
            uint color = state switch
            {
                GenerationObserver.Loaded => 0x60FFFFFF,
                GenerationObserver.Failed => Red,
                GenerationObserver.Waiting => 0xFF707070,

                // From yellow to green, stage after stage.
                _ => 0xFF00FF00 | (uint)(255 - Math.Min(255, 255 * (state - GenerationObserver.Waiting) / Math.Max(1, status.Stages.Count))),
            };
            list.AddRect(a + Vector2.One, b - Vector2.One, color);
        }
    }

    private static void DrawBoxes(ImDrawListPtr list, in Map map, GenerationViewPicture picture)
    {
        foreach (GenerationViewBox box in picture.Boxes)
        {
            (Vector2 a, Vector2 b) = map.ToScreen(box.MinX, box.MinV, box.MaxX + 1L, box.MaxV + 1L);
            list.AddRect(a, b, box.IsPiece ? 0xFF00A5FF : Red);
        }
    }

    private static void ShowPoint(in Map map, GenerationViewPicture picture)
    {
        Vector2 point = (ImGui.GetMousePos() - map.Origin) / map.Cell;
        (int u, int v) = (Math.Clamp((int)point.X, 0, Points - 1), Math.Clamp((int)point.Y, 0, Points - 1));
        long x = picture.Corner.X + ((long)u * picture.Step);
        long y = picture.Vertical ? picture.Corner.Y - ((long)v * picture.Step) : picture.Corner.Y;
        long z = picture.Vertical ? picture.Corner.Z : picture.Corner.Z + ((long)v * picture.Step);
        byte value = picture.Points[(v * Points) + u];
        string text = value == GenerationPicture.Nothing ? "nothing"
            : picture.Layer > 0 ? FormattableString.Invariant($"{picture.Min + (value * (picture.Max - picture.Min) / 254):F3}")
            : value < picture.Biomes.Count ? picture.Biomes[value] : "nothing";
        long along = picture.Vertical ? y : z;
        IEnumerable<string> structures = picture.Boxes
            .Where(b => !b.IsPiece && x >= b.MinX && x <= b.MaxX && along >= b.MinV && along <= b.MaxV && b.Structure < picture.Structures.Count)
            .Select(b => picture.Structures[(int)b.Structure]);

        // Not the tooltip that takes a format: a name may have a percent sign.
        ImGui.BeginTooltip();
        ImGui.TextUnformatted(FormattableString.Invariant($"{x} {y} {z}"));
        ImGui.TextUnformatted(text);
        foreach (string structure in structures) ImGui.TextUnformatted(structure);
        ImGui.EndTooltip();
    }

    private static void DrawLegend(GenerationViewPicture picture)
    {
        if (picture.Layer > 0)
        {
            ImGui.TextUnformatted(FormattableString.Invariant($"From {picture.Min:F3} (black) to {picture.Max:F3} (white)."));
            return;
        }

        if (!ImGui.TreeNode("Biomes in view")) return;
        foreach (string biome in picture.Biomes)
        {
            ImGui.ColorButton(biome, ImGui.ColorConvertU32ToFloat4(GetColor(biome)), ImGuiColorEditFlags.NoTooltip);
            ImGui.SameLine();
            ImGui.TextUnformatted(biome);
        }

        ImGui.TreePop();
    }

    private static void DrawStatus(GenerationViewStatus status)
    {
        if (!ImGui.CollapsingHeader("Dimension", ImGuiTreeNodeFlags.DefaultOpen)) return;
        ImGui.TextUnformatted(FormattableString.Invariant($"{status.Generator} in the dimension {status.Dimension}"));
        if (status.Player is { } player) ImGui.TextUnformatted(FormattableString.Invariant($"Player at {player.X} {player.Y} {player.Z}: {status.Biome}"));
        foreach (GenerationViewAxis axis in status.Axes) ImGui.TextUnformatted(FormattableString.Invariant($"  {axis.Name}: {axis.Value:F4}"));
        ImGui.TextUnformatted(FormattableString.Invariant($"Chunks that wait: {status.PendingChunks}"));
        ImGui.TextUnformatted(FormattableString.Invariant($"Proto-chunks: {status.ProtoChunks}, columns: {status.Columns}"));
        ImGui.TextUnformatted(FormattableString.Invariant($"Stages started: {status.StagesScheduled}"));
    }

    private static void DrawStages(GenerationViewStatus status)
    {
        if (!ImGui.CollapsingHeader("Stages", ImGuiTreeNodeFlags.DefaultOpen)) return;
        if (!status.IsProfiled) ImGui.TextDisabled("The profiler of the server is off: turn it on for the times.");
        if (!ImGui.BeginTable("stages", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV)) return;
        ImGui.TableSetupColumn("Stage");
        ImGui.TableSetupColumn("Runs");
        ImGui.TableSetupColumn("Mean (ms)");
        ImGui.TableSetupColumn("Longest (ms)");
        ImGui.TableHeadersRow();
        foreach (GenerationViewStage stage in status.Stages)
        {
            ImGui.TableNextRow();
            Cell(stage.Name);
            Cell(FormattableString.Invariant($"{stage.Runs}"));
            Cell(FormattableString.Invariant($"{(stage.Runs == 0 ? 0 : stage.TotalMilliseconds / stage.Runs):F3}"));
            Cell(FormattableString.Invariant($"{stage.MaxMilliseconds:F3}"));
        }

        ImGui.EndTable();

        static void Cell(string text)
        {
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(text);
        }
    }

    private static void DrawAreas(GenerationViewStatus status)
    {
        if (status.Areas.Count == 0 || !ImGui.CollapsingHeader("Areas generated in advance", ImGuiTreeNodeFlags.DefaultOpen)) return;
        foreach (GenerationViewArea area in status.Areas)
        {
            ulong done = area.Generated + area.Skipped + area.Failed;
            ImGui.TextUnformatted(FormattableString.Invariant($"Dimension {area.Dimension}, {area.State}: {done} of {area.Total} chunks, {area.Skipped} already saved, {area.Failed} failed"));
        }
    }

    private void DrawCheck(GenerationViewLink link)
    {
        if (!ImGui.CollapsingHeader("Generate a chunk again")) return;
        ImGui.InputInt3("Chunk", ref _chunk[0]);
        if (link.Status?.Player is { } player && ImGui.Button("Chunk of the player"))
        {
            ChunkCoordinate at = VoxelCoordinates.ToChunk(new BlockCoordinate(player.X, player.Y, player.Z));
            (_chunk[0], _chunk[1], _chunk[2]) = (at.X, at.Y, at.Z);
        }

        if (ImGui.Button("Generate and compare")) (_isAsked, _isSent) = (true, link.Regenerate(new ChunkCoordinate(_chunk[0], _chunk[1], _chunk[2])));
        ImGui.TextDisabled("The chunk is generated twice, apart: the world does not change.");
        if (!_isAsked) return;
        if (!_isSent) ImGui.TextDisabled("Not connected to a server.");
        else if (link.Regeneration is not { } result) ImGui.TextDisabled("The server generates it.");
        else ShowText(Describe(result));
    }

    private static string Describe(GenerationViewRegeneration result)
    {
        string chunk = FormattableString.Invariant($"The chunk {result.Chunk?.X} {result.Chunk?.Y} {result.Chunk?.Z}");
        if (result.Problem.Length > 0) return $"{chunk} was not generated: {result.Problem}";
        if (result.Stage.Length > 0) return FormattableString.Invariant($"{chunk} is not deterministic: the stage '{result.Stage}' gives two results in the chunk {result.StageChunk?.X} {result.StageChunk?.Y} {result.StageChunk?.Z}.");
        if (result.DifferentBlocks > 0) return FormattableString.Invariant($"{chunk} is deterministic, but {result.DifferentBlocks} natural blocks in memory are others.");
        return result.IsLoaded ? $"{chunk} is identical, and so are its natural blocks in memory." : $"{chunk} is identical both times. It is not in memory.";
    }

    // Dear ImGui reads a wrapped text as a format.
    private static void ShowText(string text) => ImGui.TextWrapped(text.Replace("%", "%%", StringComparison.Ordinal));

    private static (int X, int Y, int Z) GetCamera(IRenderer renderer)
    {
        BlockCoordinate block = GenerationViewLink.ToBlock(renderer.MainView.Camera.Position);
        return (block.X, block.Y, block.Z);
    }

    // The same color for the same biome, in every picture.
    private static uint GetColor(string biome)
    {
        uint hash = 2166136261;
        foreach (char letter in biome) hash = (hash ^ letter) * 16777619;
        hash ^= hash >> 15;
        return 0xFF000000 | ((64 + (hash % 176)) << 16) | ((64 + ((hash >> 8) % 176)) << 8) | (64 + ((hash >> 16) % 176));
    }

    /// <summary>Where the blocks of a picture are on the screen.</summary>
    private readonly record struct Map(GenerationViewPicture Picture, Vector2 Origin, float Cell)
    {
        public Vector2 ToScreen(double x, double v)
        {
            double step = Picture.Step;

            // The first line of a cut is the highest one, up to the top of its block.
            double line = Picture.Vertical ? Picture.Corner.Y + step - v : v - Picture.Corner.Z;
            return Origin + new Vector2((float)((x - Picture.Corner.X) / step * Cell), (float)(line / step * Cell));
        }

        /// <summary>Gets two opposite corners, the first at the top left.</summary>
        public (Vector2 First, Vector2 Second) ToScreen(double minX, double minV, double maxX, double maxV)
        {
            (Vector2 a, Vector2 b) = (ToScreen(minX, minV), ToScreen(maxX, maxV));
            return (Vector2.Min(a, b), Vector2.Max(a, b));
        }
    }

    // Only the isolation class creates it, so the types of nDebug load only when nDebug is active.
    private sealed class Content(GenerationWindow owner) : IDebugWindow
    {
        public void Draw(DebugWindow window) => owner.Draw();
    }
}
