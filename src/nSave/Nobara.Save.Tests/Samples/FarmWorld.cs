// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Core.Logging;

namespace Nobara.Save.Tests.Samples;

// The sample of the guide on saving a world: a game module opens the world
// of its server, and saves it when it sees fit.

/// <summary>The world of the server of a farming game.</summary>
/// <param name="context">The context of the module.</param>
public sealed class FarmWorld(ModuleContext context)
{
    private readonly IWorldSaves _saves = context.Resolve<IWorldSaves>();
    private readonly IWorldSessions _sessions = context.Resolve<IWorldSessions>();
    private readonly IStorageBackends _backends = context.Resolve<IStorageBackends>();

    /// <summary>Opens the world, or creates it the first time.</summary>
    /// <param name="name">The name of the world.</param>
    public void Open(string name)
    {
        if (_backends.Active.WorldExists(name)) _saves.OpenInNextSession(name);
        else _saves.CreateInNextSession(name);
        _sessions.Start();
    }

    /// <summary>Saves the world, such as when every player sleeps.</summary>
    /// <returns>Whether the world is saved.</returns>
    public async Task<bool> Save()
    {
        SavePointResult point = await _saves.RequestPoint();
        if (!point.Succeeded) context.Logger.Error($"The farm is not saved: {point.Message}");
        return point.Succeeded;
    }

    /// <summary>Saves the world, then closes it.</summary>
    public void Close()
    {
        _ = _saves.RequestPoint();
        _sessions.End();
    }

    /// <summary>Keeps a copy of the world as it is now, under another name.</summary>
    /// <param name="copy">The name of the copy.</param>
    /// <returns>A task that completes once the copy is made.</returns>
    public async Task Backup(string copy)
    {
        if (await Save()) await _saves.Duplicate(_saves.Current!.Name, copy, new DuplicateWorldOptions { KeepId = true });
    }
}
