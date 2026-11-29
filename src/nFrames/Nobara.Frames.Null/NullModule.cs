// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Configuration;

[assembly: ModuleEntry(typeof(Nobara.Frames.Null.NullModule))]

namespace Nobara.Frames.Null;

/// <summary>
/// The module of the null window backend: it publishes
/// <see cref="INullWindow"/> and registers the backend <c>null</c> with
/// nFrames during its initialization.
/// </summary>
public sealed class NullModule : IModule
{
    private NullBackend? _backend;
    private SettingSubscription? _settings;

    /// <inheritdoc/>
    public void Register(ModuleContext context)
    {
        _backend = new NullBackend(TimeProvider.System, context.Logger);
        context.Publish<INullWindow>(_backend);
    }

    /// <inheritdoc/>
    public void Initialize(ModuleContext context)
    {
        _backend!.FrameRate = context.Settings.GetInt(NullSettings.FrameRate);
        _settings = context.Settings.Subscribe(key =>
        {
            if (key == NullSettings.FrameRate)
            {
                _backend.FrameRate = context.Settings.GetInt(NullSettings.FrameRate);
            }
        });
        context.Resolve<IWindowBackends>().Register(context, _backend);
    }

    /// <inheritdoc/>
    public void Release(ModuleContext context) => _settings?.Dispose();
}
