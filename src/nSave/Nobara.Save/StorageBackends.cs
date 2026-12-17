// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Configuration;
using Nobara.Core.Logging;

namespace Nobara.Save;

/// <summary>
/// Where storage backends register, and which one nSave uses. A backend
/// module resolves it with <c>context.Resolve&lt;IStorageBackends&gt;()</c>
/// during its initialization and registers its backend there; nSave chooses
/// one when it starts, from <c>save.backend</c>.
/// </summary>
public interface IStorageBackends
{
    /// <summary>Gets the backends registered, in the order of their registration.</summary>
    IReadOnlyList<IStorageBackend> Registered { get; }

    /// <summary>Gets the backend that nSave uses.</summary>
    /// <exception cref="InvalidOperationException">nSave has not started.</exception>
    IStorageBackend Active { get; }

    /// <summary>Registers a backend.</summary>
    /// <param name="module">The module of the backend.</param>
    /// <param name="backend">The backend.</param>
    /// <exception cref="InvalidOperationException">nSave has started already, or a backend of the same name is registered.</exception>
    void Register(ModuleContext module, IStorageBackend backend);
}

/// <summary>The names of worlds, as every backend accepts them.</summary>
public static class WorldNames
{
    /// <summary>The longest name of a world, in characters.</summary>
    public const int MaxLength = 64;

    /// <summary>
    /// Tells whether a text is a valid world name: 1 to <see cref="MaxLength"/>
    /// ASCII letters, digits, spaces, <c>.</c>, <c>_</c> and <c>-</c>, neither
    /// starting nor ending with a space or <c>.</c>, and none of the names
    /// that some systems reserve, such as <c>CON</c>. Backends compare world
    /// names without regard to case.
    /// </summary>
    /// <param name="name">The text.</param>
    /// <returns><see langword="true"/> when it is valid.</returns>
    public static bool IsValid(string? name)
    {
        if (name is null || name.Length is 0 or > MaxLength || name[0] is ' ' or '.' || name[^1] is ' ' or '.')
        {
            return false;
        }

        foreach (char c in name)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '_' or '-'))
            {
                return false;
            }
        }

        int dot = name.IndexOf('.', StringComparison.Ordinal);
        string stem = (dot < 0 ? name : name[..dot]).ToUpperInvariant();
        return !(stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] is >= '1' and <= '9'));
    }

    /// <summary>Throws when a text is not a valid world name.</summary>
    /// <param name="name">The text.</param>
    /// <exception cref="StorageException">The name is not valid (<see cref="StorageFailure.InvalidWorldName"/>).</exception>
    public static void Check(string name)
    {
        if (!IsValid(name))
        {
            throw new StorageException(StorageFailure.InvalidWorldName, $"'{name}' is not a valid world name: it needs 1 to {MaxLength} ASCII letters, digits, spaces, '.', '_' and '-', not at the start or the end for a space or '.'.");
        }
    }
}

/// <summary>The registry of the storage backends of one context.</summary>
internal sealed class StorageBackends(Logger logger) : IStorageBackends
{
    private readonly List<(ModuleContext Module, IStorageBackend Backend)> _backends = [];
    private readonly List<IStorageBackend> _registered = [];
    private IStorageBackend? _active;

    public IReadOnlyList<IStorageBackend> Registered => _registered;

    public IStorageBackend Active => _active ?? throw new InvalidOperationException("nSave has not started: the storage backend is chosen when it starts.");

    public void Register(ModuleContext module, IStorageBackend backend)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(backend);
        if (_active is not null)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' registers storage backend '{backend.Name}' after nSave started; backends register during initialization.");
        }

        foreach ((ModuleContext other, IStorageBackend existing) in _backends)
        {
            if (string.Equals(existing.Name, backend.Name, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Modules '{other.Module.Id}' and '{module.Module.Id}' both register a storage backend named '{backend.Name}'.");
            }
        }

        _backends.Add((module, backend));
        _registered.Add(backend);
        logger.Debug($"Storage backend '{backend.Name}' registered by module '{module.Module.Id}'.");
    }

    /// <summary>Chooses the backend named by <c>save.backend</c>, or the first one registered.</summary>
    public IStorageBackend Choose(ModuleSettings settings)
    {
        if (_backends.Count == 0)
        {
            throw new InvalidOperationException("No storage backend is registered: a server distribution needs a backend module of nobara.save, such as nobara.save.disk.");
        }

        IStorageBackend chosen = _backends[0].Backend;
        string wanted = settings.GetString(SaveSettings.Backend);
        if (wanted.Length > 0 && !string.Equals(wanted, SaveSettings.AutomaticBackend, StringComparison.OrdinalIgnoreCase))
        {
            IStorageBackend? named = _registered.Find(backend => string.Equals(backend.Name, wanted, StringComparison.OrdinalIgnoreCase));
            if (named is null)
            {
                logger.Warning($"'{SaveSettings.Backend}' names the storage backend '{wanted}', which no module registers; nSave uses '{chosen.Name}'. Registered: {string.Join(", ", _registered.Select(b => b.Name))}.");
            }
            else
            {
                chosen = named;
            }
        }

        _active = chosen;
        logger.Info($"nSave stores worlds with backend '{chosen.Name}'.");
        return chosen;
    }
}
