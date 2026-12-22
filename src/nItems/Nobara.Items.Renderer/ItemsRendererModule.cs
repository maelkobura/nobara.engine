// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

[assembly: ModuleEntry(typeof(Nobara.Items.Renderer.ItemsRendererModule))]

namespace Nobara.Items.Renderer;

/// <summary>
/// The module of the look of items: it publishes <c>IItemVisuals</c>,
/// and draws the icons at the insertion point of the user interface, before
/// the engines of user interface.
/// </summary>
public sealed class ItemsRendererModule : IModule
{
    /// <summary>The identifier of the module.</summary>
    public const string ModuleId = "nobara.items.renderer";
}
