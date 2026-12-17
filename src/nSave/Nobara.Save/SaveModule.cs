// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

[assembly: ModuleEntry(typeof(Nobara.Save.SaveModule))]

namespace Nobara.Save;

/// <summary>
/// The save module: it defines the storage contract, keeps the registry of
/// the storage backends, chooses one when it starts, and compresses blobs in
/// the save format. It publishes <see cref="IStorageBackends"/> and
/// <see cref="SaveCompression"/>. It runs on servers only, and never touches
/// a file system itself.
/// </summary>
public sealed class SaveModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.save";

    private StorageBackends? _backends;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _backends = new StorageBackends(context.Logger);
        context.Publish<IStorageBackends>(_backends);
        context.Publish(new SaveCompression(context.Settings.GetInt(SaveSettings.CompressionLevel)));
    }

    /// <inheritdoc/>
    /// <remarks>Chooses the backend from <c>save.backend</c>.</remarks>
    public void Start(ModuleContext context) => _backends!.Choose(context.Settings);
}

/// <summary>The names of the configuration keys of nSave.</summary>
public static class SaveSettings
{
    /// <summary>The name of the storage backend, or <see cref="AutomaticBackend"/>. Scope <c>distribution</c>; read at start.</summary>
    public const string Backend = "save.backend";

    /// <summary>The zstd level of the blobs, from 1 to 19, for every world. Scope <c>distribution</c>; read at start.</summary>
    public const string CompressionLevel = "save.compressionLevel";

    /// <summary>The value of <see cref="Backend"/> that takes the first backend registered.</summary>
    public const string AutomaticBackend = "auto";
}
