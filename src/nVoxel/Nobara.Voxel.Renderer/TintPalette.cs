// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Renderer;

namespace Nobara.Voxel.Renderer;

/// <summary>
/// The palette of tints of the chunks, that the blocks and other modules fill.
/// It is made again as a whole after a hot reload; a color that both have
/// keeps its index, and a color that is gone keeps its place as long as there
/// is room, so the chunks that wait for their remesh keep their colors.
/// </summary>
internal sealed class TintPalette
{
    private const uint White = 0xFFFFFF;

    private readonly Dictionary<uint, int> _indices = new() { [White] = 0 };
    private readonly HashSet<int> _taken = [0];
    private readonly List<uint> _colors;
    private readonly List<string> _problems = [];
    private readonly SortedDictionary<string, (HashSet<uint> Colors, SortedSet<string> Requesters)> _requests = new(StringComparer.Ordinal);

    /// <summary>Starts a palette.</summary>
    /// <param name="previous">The palette in use, whose indices are kept.</param>
    /// <param name="requested">A palette with the same requests, whose colors must keep their index: see <see cref="HasReplaced"/>.</param>
    public TintPalette(TintPalette? previous = null, TintPalette? requested = null)
    {
        _colors = previous is null ? [White] : [.. previous._colors];
        if (requested is null) return;
        foreach (uint color in requested._indices.Keys)
        {
            int index = _colors.IndexOf(color);
            if (index > 0) _taken.Add(index);
        }
    }

    /// <summary>
    /// Gets whether a color took the place of another one, which a later
    /// request may still need: the palette is then made once more, knowing
    /// every request.
    /// </summary>
    public bool HasReplaced { get; private set; }

    /// <summary>Gets the colors by index, in linear values, with those that the previous palette leaves.</summary>
    public Vector3[] ToLinear() => [.. _colors.Select(c => new Vector3(Linear(c >> 16), Linear((c >> 8) & 0xFF), Linear(c & 0xFF)))];

    /// <summary>Gives the requests of a module to the palette.</summary>
    /// <param name="moduleId">The identifier of the module, for the message when the palette is full.</param>
    public ITintPalette For(string moduleId) => new ModuleRequests(this, moduleId);

    /// <summary>Gets what stops the use of the palette: the problems of the modules, and too many colors, with every module that asks for some.</summary>
    public IReadOnlyList<string> GetProblems()
    {
        int colors = _indices.Count - 1;
        string[] problems = [.. _problems.Distinct(StringComparer.Ordinal)];
        if (colors <= ChunkVertex.MaxTint) return problems;
        IEnumerable<string> requests = _requests.Select(r => $"{r.Key} asks for {r.Value.Colors.Count}, for {string.Join(", ", r.Value.Requesters)}");
        return [.. problems, $"The chunks have {colors} tints, and a chunk vertex holds {ChunkVertex.MaxTint}: {string.Join("; ", requests)}."];
    }

    private int Request(string moduleId, uint color, string requester)
    {
        if (color == White) return 0;
        if (!_requests.TryGetValue(moduleId, out (HashSet<uint> Colors, SortedSet<string> Requesters) requests))
        {
            requests = ([], new SortedSet<string>(StringComparer.Ordinal));
            _requests.Add(moduleId, requests);
        }

        requests.Colors.Add(color);
        requests.Requesters.Add(requester);
        if (_indices.TryGetValue(color, out int index)) return index;
        index = Place(color);
        _indices.Add(color, index);
        return index;
    }

    // The index that the color had, else a new one, else that of a color that nothing asked for so far; 0 when the palette is full.
    private int Place(uint color)
    {
        int index = _colors.IndexOf(color);
        if (index > 0)
        {
            _taken.Add(index);
            return index;
        }

        if (_colors.Count <= ChunkVertex.MaxTint)
        {
            _colors.Add(color);
            _taken.Add(_colors.Count - 1);
            return _colors.Count - 1;
        }

        for (int i = 1; i <= ChunkVertex.MaxTint; i++)
        {
            if (_taken.Add(i))
            {
                _colors[i] = color;
                HasReplaced = true;
                return i;
            }
        }

        return 0;
    }

    // An 8-bit sRGB channel as a linear value.
    private static float Linear(uint channel)
    {
        float c = channel / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    private sealed class ModuleRequests(TintPalette palette, string moduleId) : ITintPalette
    {
        public int Request(byte red, byte green, byte blue, string requester)
        {
            ArgumentException.ThrowIfNullOrEmpty(requester);
            return palette.Request(moduleId, ((uint)red << 16) | ((uint)green << 8) | blue, requester);
        }

        public void AddProblem(string problem)
        {
            ArgumentException.ThrowIfNullOrEmpty(problem);
            palette._problems.Add(problem);
        }
    }
}
