// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Voxel.Renderer;

/// <summary>
/// The palette of tints while nVoxel.Renderer fills it: every module whose
/// geometry goes with the chunks asks it for its colors.
/// </summary>
/// <remarks>
/// A vertex of a chunk names its tint by an index on 7 bits, so the blocks and
/// all the modules share 127 colors besides white.
/// </remarks>
public interface ITintPalette
{
    /// <summary>Asks for a color, in sRGB. Two requests of the same color share an index; white is index 0 and takes no place.</summary>
    /// <param name="red">The red channel.</param>
    /// <param name="green">The green channel.</param>
    /// <param name="blue">The blue channel.</param>
    /// <param name="requester">What needs the color, for the message when the palette is full: the identifier of a resource.</param>
    /// <returns>The index of the color, from 0 to 127, for <see cref="Nobara.Renderer.ChunkVertex"/>.</returns>
    int Request(byte red, byte green, byte blue, string requester);

    /// <summary>
    /// Reports a value that cannot be read. It stops the start with a
    /// <see cref="BlockVisualException"/>; in a hot reload, it keeps the
    /// previous palette.
    /// </summary>
    /// <param name="problem">The problem, with its file and line.</param>
    void AddProblem(string problem);
}

/// <summary>The tints of the blocks of one chunk, frozen for the job that meshes it.</summary>
public abstract class ChunkTints
{
    /// <summary>The value of <see cref="GetTint"/> for a block that has its own tint.</summary>
    public const int Own = -1;

    /// <summary>Gets the tint of a state in a cell. It runs in the job, for each visible face: it reads nothing that changes.</summary>
    /// <param name="state">The state, one that depends on its position.</param>
    /// <param name="cell">The cell.</param>
    /// <returns>The index in the palette, or <see cref="Own"/>.</returns>
    [HotPath]
    public abstract int GetTint(uint state, LocalBlockCoordinate cell);
}
