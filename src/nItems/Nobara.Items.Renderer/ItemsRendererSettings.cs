// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Items.Renderer;

/// <summary>The names of the configuration keys of nItems.Renderer. They are read when the module starts.</summary>
public static class ItemsRendererSettings
{
    /// <summary>The width and the height of icons, in pixels, from 16 to 512. Scope <c>distribution</c>.</summary>
    public const string IconSize = "itemsrenderer.iconSize";

    /// <summary>The largest number of icons drawn in one frame, from 1 to 64. Scope <c>distribution</c>.</summary>
    public const string IconsPerFrame = "itemsrenderer.iconsPerFrame";

    /// <summary>The thickness of an extruded sprite, where its longest side measures 1. Scope <c>distribution</c>.</summary>
    public const string SpriteThickness = "itemsrenderer.spriteThickness";

    /// <summary>The alpha from which a texel of a sprite is opaque, up to 1. Scope <c>distribution</c>.</summary>
    public const string AlphaThreshold = "itemsrenderer.alphaThreshold";
}
