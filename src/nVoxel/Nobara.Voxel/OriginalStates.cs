// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Voxel;

/// <summary>
/// The states that saved cells had and that this context lacks, by number:
/// the stable identifier of a block whose module is absent, or of a state
/// that a block no longer has. Such a cell holds another state, the
/// placeholder or the closest state of the block, and the number of its
/// original state (<see cref="Chunk.GetOriginalState"/>), so that a save
/// writes it again as it was. Resolve it with
/// <c>context.Resolve&lt;IOriginalStates&gt;()</c>.
/// </summary>
/// <remarks>Any thread may call it. A number means nothing outside its context: it is neither saved nor sent.</remarks>
public interface IOriginalStates
{
    /// <summary>Gives the number of an identifier: the same one each time.</summary>
    /// <param name="identifier">The stable identifier, such as <c>block:example.blocks.lamp[lit=true]</c>.</param>
    /// <param name="original">Receives the number, from 1 on; 0 on failure.</param>
    /// <returns><see langword="false"/> when the context has given its 65,535 numbers.</returns>
    bool TryAdd(string identifier, out uint original);

    /// <summary>Gets the identifier of a number.</summary>
    /// <param name="original">The number.</param>
    /// <returns>The stable identifier.</returns>
    /// <exception cref="ArgumentOutOfRangeException">No identifier has the number.</exception>
    string GetIdentifier(uint original);
}

/// <summary>The original states of one context.</summary>
internal sealed class OriginalStates : IOriginalStates
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, uint> _numbers = new(StringComparer.Ordinal);
    private readonly List<string> _identifiers = [];

    public bool TryAdd(string identifier, out uint original)
    {
        ArgumentException.ThrowIfNullOrEmpty(identifier);
        lock (_lock)
        {
            if (_numbers.TryGetValue(identifier, out original)) return true;
            if (_identifiers.Count == ushort.MaxValue) return false;
            _identifiers.Add(identifier);
            original = (uint)_identifiers.Count;
            _numbers.Add(identifier, original);
            return true;
        }
    }

    public string GetIdentifier(uint original)
    {
        lock (_lock)
        {
            if (original == 0 || original > (uint)_identifiers.Count) throw new ArgumentOutOfRangeException(nameof(original), original, "No original state has this number.");
            return _identifiers[(int)original - 1];
        }
    }
}
