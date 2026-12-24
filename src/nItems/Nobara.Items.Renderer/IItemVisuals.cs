// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Graphics;
using Nobara.Items;
using Nobara.Renderer;

namespace Nobara.Items.Renderer;

/// <summary>
/// The look of items: a mesh for an item held or on the ground, and an icon
/// for a user interface. Resolve it with
/// <c>context.Resolve&lt;IItemVisuals&gt;()</c>.
/// </summary>
/// <remarks>
/// Meshes and icons are made the first time they are asked for, and kept: from
/// then on, asking for them allocates nothing.
/// Call the service on the loop thread of the client context, once
/// nItems.Renderer has started.
/// </remarks>
public interface IItemVisuals
{
    /// <summary>Gets the width and the height of icons, in pixels.</summary>
    int IconSize { get; }

    /// <summary>Gets what was made and what waits.</summary>
    ItemVisualStatistics Statistics { get; }

    /// <summary>Gets the mesh of an item, to draw it in the world.</summary>
    /// <param name="item">The item.</param>
    /// <returns>The mesh, always the same object for an item.</returns>
    /// <exception cref="InvalidOperationException">nItems.Renderer has not started.</exception>
    ItemMesh GetMesh(ItemType item);

    /// <summary>Gets the icon of an item, and has it drawn if it is not yet.</summary>
    /// <param name="item">The item.</param>
    /// <returns>The icon, always the same object for an item; it shows a provisional image until <see cref="ItemIcon.IsReady"/>.</returns>
    /// <exception cref="InvalidOperationException">nItems.Renderer has not started.</exception>
    ItemIcon GetIcon(ItemType item);

    /// <summary>Creates an icon that turns, for an item that a user interface puts forward, such as the selected one.</summary>
    /// <remarks>
    /// Unlike the still icon, it is not shared, and it is drawn again each time
    /// its angle changes: create one for each item that turns at the same time,
    /// and give it another item rather than creating another icon.
    /// </remarks>
    /// <param name="item">The item it shows first.</param>
    /// <returns>The icon, at the angle 0; the caller disposes it.</returns>
    /// <exception cref="InvalidOperationException">nItems.Renderer has not started.</exception>
    TurningItemIcon CreateTurningIcon(ItemType item);
}

/// <summary>What an item is shown as.</summary>
public enum ItemLook
{
    /// <summary>Nothing: the item declares no look that can be shown.</summary>
    None,

    /// <summary>The model that the item declares.</summary>
    Model,

    /// <summary>The block that the item places.</summary>
    Block,

    /// <summary>The sprite that the item declares, with thickness.</summary>
    Sprite,
}

/// <summary>The mesh of an item, from <see cref="IItemVisuals.GetMesh"/>.</summary>
/// <remarks>
/// A block and a sprite are centered on the origin, their cell or their
/// longest side measures 1, and a sprite faces +Z. A model keeps the
/// placement and the size of its file; see <see cref="RenderMesh.BoundsMin"/>.
/// The item of a multi-block shows all its cells: the cell of its origin is
/// the one that is centered.
/// </remarks>
public sealed class ItemMesh
{
    internal ItemMesh(ItemType item) => Item = item;

    /// <summary>Gets the item.</summary>
    public ItemType Item { get; }

    /// <summary>Gets what the item is shown as.</summary>
    public ItemLook Look { get; internal set; }

    /// <summary>Gets the mesh, with a material for each part, to give to an object of the render world; <see langword="null"/> when the item shows nothing.</summary>
    public RenderMesh? Mesh { get; internal set; }

    /// <summary>
    /// Gets the number of times a hot reload changed the look; 0 at start.
    /// <see cref="Mesh"/> may then be another object: a module that keeps it
    /// reads it again. The previous one can still be drawn.
    /// </summary>
    public int Version { get; internal set; }

    /// <inheritdoc/>
    public override string ToString() => $"{Item.ObjectId} ({Look})";
}

/// <summary>The icon of an item, from <see cref="IItemVisuals.GetIcon"/>: a layer of a texture array.</summary>
/// <remarks>
/// The first row of the layer is the top of the icon. The background is
/// transparent, and the colors are multiplied by alpha: blend them with the
/// factors one and one minus the source alpha. The texture can be sampled
/// from the insertion point of the user interface on.
/// </remarks>
public sealed class ItemIcon
{
    internal ItemIcon(ItemType item, Texture provisional)
    {
        Item = item;
        Texture = provisional;
    }

    /// <summary>Gets the item.</summary>
    public ItemType Item { get; }

    /// <summary>Gets whether the icon is drawn; until then, the texture and the layer are those of a provisional image.</summary>
    public bool IsReady { get; internal set; }

    /// <summary>Gets the texture array that holds the icon. Read it again until the icon is ready.</summary>
    public Texture Texture { get; internal set; }

    /// <summary>Gets the layer of the icon in the array.</summary>
    public int Layer { get; internal set; }

    /// <summary>Gets the number of times the icon was drawn: 0 for the provisional image, and one more after each hot reload that changes it.</summary>
    public int Version { get; internal set; }

    /// <inheritdoc/>
    public override string ToString() => $"{Item.ObjectId} ({(IsReady ? "layer " + Layer : "provisional")})";
}

/// <summary>What nItems.Renderer made and what waits.</summary>
/// <param name="Meshes">The number of items whose look was made.</param>
/// <param name="Icons">The number of icons ready.</param>
/// <param name="Pending">The number of icons that wait to be drawn, for the first time or again.</param>
/// <param name="Drawn">The number of icons drawn since the start, those drawn again included, and turning icons left out.</param>
/// <param name="IconArrays">The number of texture arrays that hold icons.</param>
public readonly record struct ItemVisualStatistics(int Meshes, int Icons, int Pending, int Drawn, int IconArrays);
