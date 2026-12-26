// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Voxel.Renderer;

/// <summary>The modules that share the palette of tints with the blocks, and the one that gives blocks a tint by position.</summary>
internal sealed class TintUsers(ModuleContext context)
{
    private readonly List<TintRegistration> _users = [];
    private TintRegistration? _source;
    private TintPalette? _palette;

    /// <summary>Gets or sets whether a module asked for the palette to be made again.</summary>
    public bool NeedsRefresh { get; set; }

    /// <summary>Gets what gives the tints that depend on the position, or <see langword="null"/>.</summary>
    public IBlockTintSource? Source => _source is not null && IsActive(_source) ? (IBlockTintSource)_source.User : null;

    public void Add(TintRegistration user)
    {
        if (user.User is IBlockTintSource)
        {
            if (_source is not null) throw new ArgumentException($"The module '{_source.Module.Module.Id}' already gives the tints of blocks by position.", nameof(user));
            _source = user;
        }

        _users.Add(user);
    }

    public void Remove(TintRegistration user)
    {
        _users.Remove(user);
        if (ReferenceEquals(_source, user)) _source = null;
    }

    /// <summary>Builds the tables of the states with a new palette, and lets the modules use it.</summary>
    /// <param name="build">Builds the tables, with the palette for the tints of the blocks.</param>
    /// <returns>The tables, with the colors of the palette.</returns>
    /// <exception cref="BlockVisualException">The palette is full, or a value cannot be read. The previous palette stays in use.</exception>
    public BlockVisuals Build(Func<ITintPalette, BlockVisuals> build)
    {
        NeedsRefresh = false;
        // By identifier: the indices do not depend on the order in which the modules load.
        TintRegistration[] users = [.. _users.Where(IsActive).OrderBy(u => u.Module.Module.Id, StringComparer.Ordinal)];
        var palette = new TintPalette(_palette);
        BlockVisuals visuals = Request(palette);
        if (palette.HasReplaced)
        {
            palette = new TintPalette(_palette, palette);
            visuals = Request(palette);
        }

        if (palette.GetProblems() is { Count: > 0 } problems) throw new BlockVisualException(problems);

        _palette = palette;
        visuals.Tints = palette.ToLinear();
        foreach (TintRegistration user in users) user.User.ApplyTints();
        if (Source is { } source) visuals.MarkPositions(source);
        return visuals;

        BlockVisuals Request(TintPalette colors)
        {
            BlockVisuals tables = build(colors.For(VoxelRendererModule.ModuleId));
            foreach (TintRegistration user in users) user.User.RequestTints(colors.For(user.Module.Module.Id));
            return tables;
        }
    }

    private bool IsActive(TintRegistration user) => user.IsActive && context.IsModuleActive(user.Module.Module.Id);
}
