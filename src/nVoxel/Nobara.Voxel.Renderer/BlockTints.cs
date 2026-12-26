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
    /// <returns>The index of the color, from 0 to 127, for <see cref="Nobara.Renderer.ChunkVertex"/>. Use it once <see cref="ITintUser.ApplyTints"/> is called.</returns>
    int Request(byte red, byte green, byte blue, string requester);

    /// <summary>
    /// Reports a value that cannot be read. It stops the start with a
    /// <see cref="BlockVisualException"/>; in a hot reload, it keeps the
    /// previous palette.
    /// </summary>
    /// <param name="problem">The problem, with its file and line.</param>
    void AddProblem(string problem);
}

/// <summary>A module that needs colors in the palette of tints (<see cref="IVoxelMeshing.RegisterTints"/>).</summary>
/// <remarks>Its methods run on the loop thread of the client context.</remarks>
public interface ITintUser
{
    /// <summary>
    /// Asks for every color that the module needs. It is called when
    /// nVoxel.Renderer starts, and again when the palette is made again, after
    /// a hot reload. Keep the indices aside: the palette may still be refused,
    /// or the colors asked for once more, with other indices.
    /// </summary>
    /// <param name="palette">The palette.</param>
    void RequestTints(ITintPalette palette);

    /// <summary>Uses the indices of the last <see cref="RequestTints"/> from now on: the palette has the colors. Every chunk is meshed again after it.</summary>
    void ApplyTints();
}

/// <summary>
/// Gives blocks a tint that depends on where they are, such as the color of
/// their biome (<see cref="IVoxelMeshing.RegisterBlockTints"/>). Where it gives
/// none, a block has its own tint, from <c>RenderTint</c>.
/// </summary>
public interface IBlockTintSource : ITintUser
{
    /// <summary>Tells whether the tint of a state depends on its position. It is asked for each state after <see cref="ITintUser.ApplyTints"/>; the other states cost nothing at a remesh.</summary>
    /// <param name="state">The state.</param>
    /// <returns><see langword="true"/> when <see cref="ChunkTints.GetTint"/> is to be asked.</returns>
    bool DependsOnPosition(uint state);

    /// <summary>Makes the object that holds the tints of one chunk for a remesh. It is used again from one remesh to the next.</summary>
    /// <returns>The object.</returns>
    ChunkTints CreateChunkTints();

    /// <summary>
    /// Freezes what gives the tints of a chunk, when its remesh starts, at the
    /// same moment as the copy of its blocks. It allocates nothing.
    /// </summary>
    /// <param name="grid">The grid.</param>
    /// <param name="chunk">The chunk.</param>
    /// <param name="tints">Receives it: an object of <see cref="CreateChunkTints"/>.</param>
    /// <returns><see langword="false"/> when every block of the chunk has its own tint.</returns>
    [HotPath]
    bool TryFreeze(Grid grid, ChunkCoordinate chunk, ChunkTints tints);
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

/// <summary>The registration of a module that needs colors in the palette of tints.</summary>
/// <remarks>Use it on the loop thread of the client context.</remarks>
public sealed class TintRegistration : IDisposable
{
    private readonly ChunkRemesher _remesher;

    internal TintRegistration(ChunkRemesher remesher, ModuleContext module, ITintUser user) => (_remesher, Module, User) = (remesher, module, user);

    /// <summary>Gets whether the module still asks for colors.</summary>
    public bool IsActive { get; private set; } = true;

    internal ModuleContext Module { get; }

    internal ITintUser User { get; }

    /// <summary>
    /// Makes the palette again at the next frame, because the colors of the
    /// module changed, such as after a hot reload. Colors that stay keep their
    /// index, and every chunk is meshed again.
    /// </summary>
    public void Refresh()
    {
        if (IsActive) _remesher.RefreshTints();
    }

    /// <summary>
    /// Meshes a chunk again, because an <see cref="IBlockTintSource"/> gives
    /// other tints to its blocks. A chunk that is not in memory is left alone.
    /// </summary>
    /// <param name="grid">The grid.</param>
    /// <param name="chunk">The chunk.</param>
    public void MarkChanged(Grid grid, ChunkCoordinate chunk)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (IsActive) _remesher.OnTintsChanged(grid, chunk);
    }

    /// <summary>Stops the use of the module: the blocks go back to their own tints. A second call does nothing.</summary>
    public void Dispose()
    {
        if (!IsActive) return;
        IsActive = false;
        _remesher.Remove(this);
    }
}
