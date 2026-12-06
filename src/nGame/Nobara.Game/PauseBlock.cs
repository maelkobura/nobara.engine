// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Game;

/// <summary>
/// A hold that keeps the simulation from pausing, taken with
/// <see cref="IGameTime.BlockPause"/>. While at least one block is held,
/// <see cref="IGameTime.CanPause"/> is <see langword="false"/>. Dispose it to
/// release the hold.
/// </summary>
public sealed class PauseBlock : IDisposable
{
    private GameTime? _owner;

    internal PauseBlock(GameTime owner, string reason)
    {
        _owner = owner;
        Reason = reason;
    }

    /// <summary>Gets why the simulation must not pause, as given when the block was taken.</summary>
    public string Reason { get; }

    /// <summary>Releases the hold. Disposing it again does nothing.</summary>
    public void Dispose()
    {
        GameTime? owner = _owner;
        if (owner is not null)
        {
            _owner = null;
            owner.Release(this);
        }
    }
}
