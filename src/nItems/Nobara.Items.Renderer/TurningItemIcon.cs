// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.InteropServices;
using Nobara.Graphics;
using Nobara.Items;

namespace Nobara.Items.Renderer;

/// <summary>
/// An icon that turns, from <see cref="IItemVisuals.CreateTurningIcon"/>, such
/// as the one of the selected slot of an inventory. The module that creates it
/// chooses the item and the angle, and disposes it.
/// </summary>
/// <remarks>
/// It has an image of its own, drawn again at the next frame when
/// <see cref="Angle"/> or <see cref="Item"/> changes, and only then. Sample it
/// as an <see cref="ItemIcon"/>: a layer of a texture array of the same size,
/// with the same orientation and the same multiplied colors.
/// Use it on the loop thread of the client context.
/// </remarks>
public sealed class TurningItemIcon : IDisposable
{
    private readonly ItemVisuals _visuals;
    private readonly IconCache _icons;
    private ItemEntry _entry;
    private ItemIcon _still;
    private float _angle;
    private TurningLook? _drawnLook;
    private float _drawnAngle;
    private bool _isDrawn;

    internal TurningItemIcon(ItemVisuals visuals, IconCache icons, ItemEntry entry, ItemIcon still, IconImage image)
    {
        _visuals = visuals;
        _icons = icons;
        _entry = entry;
        _still = still;
        Image = image;
    }

    /// <summary>Gets or sets the item. The still icon of a new item shows until its turning icon is drawn.</summary>
    /// <exception cref="ObjectDisposedException">The icon is disposed.</exception>
    /// <exception cref="InvalidOperationException">The value is set and nItems.Renderer is not started.</exception>
    public ItemType Item
    {
        get => _entry.Mesh.Item;
        set
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            ItemEntry entry = _visuals.Entry(value);
            if (entry != _entry)
            {
                _still = _visuals.GetIcon(value);
                _entry = entry;
                _isDrawn = false;
            }
        }
    }

    /// <summary>
    /// Gets or sets the angle around the vertical axis of the item, in radians,
    /// counterclockwise seen from above. At 0, the default, the item is seen as
    /// in its still icon.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The icon is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The value is not finite.</exception>
    public float Angle
    {
        get => _angle;
        set
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (!float.IsFinite(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "An angle is a finite number of radians.");
            }

            _angle = value;
        }
    }

    /// <summary>Gets whether the image of the item is drawn; until then, the texture and the layer are those of its still icon.</summary>
    public bool IsReady => _isDrawn;

    /// <summary>Gets the texture array that holds the icon. Read it again at each frame, since it changes with <see cref="IsReady"/>.</summary>
    public Texture Texture => _isDrawn ? Image.Target.Texture : _still.Texture;

    /// <summary>Gets the layer of the icon in the array. Read it with <see cref="Texture"/>.</summary>
    public int Layer => _isDrawn ? 0 : _still.Layer;

    /// <summary>Gets whether the icon is disposed.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Gets the number of times the image was drawn, for tests.</summary>
    internal int DrawCount { get; private set; }

    internal IconImage Image { get; }

    /// <summary>Gets the look that the pass draws, once prepared.</summary>
    internal TurningLook Look => _drawnLook!;

    /// <summary>Frees the image. Stop showing it first: a user interface cannot sample it afterward.</summary>
    public void Dispose()
    {
        if (!IsDisposed)
        {
            _icons.Remove(this);
            Release();
        }
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Item.ObjectId} ({_angle} rad)";

    /// <summary>Writes the view and the angle to the buffers of the frame, if the image must be drawn again.</summary>
    /// <returns><see langword="true"/> when the pass has to draw the image.</returns>
    internal bool Prepare(GraphicsDevice device)
    {
        TurningLook look = _visuals.TurningLookOf(_entry);
        if (_isDrawn && look == _drawnLook && (_angle == _drawnAngle || !look.Turns))
        {
            return false;
        }

        _drawnLook = look;
        _drawnAngle = _angle;
        Image.Write(device, look.View, look.Turns ? IconFraming.Turn(look.Pivot, _angle) : Matrix4x4.Identity);
        return true;
    }

    /// <summary>Notes that the commands that draw the image are recorded.</summary>
    internal void Drawn()
    {
        _isDrawn = true;
        DrawCount++;
    }

    /// <summary>Forgets the image, whose commands were dropped.</summary>
    internal void Forget() => _isDrawn = false;

    /// <summary>Frees the image, without telling the cache.</summary>
    internal void Release()
    {
        IsDisposed = true;
        _isDrawn = false;
        Image.Dispose();
    }
}

/// <summary>How an item is drawn while it turns: its parts, the view that keeps it whole at every angle, and the axis.</summary>
internal sealed record TurningLook(List<IconPart> Parts, Matrix4x4 View, Vector3 Pivot, bool Turns);

/// <summary>What the image of a turning icon is drawn with: its texture, and its view and its transform for each frame in flight.</summary>
internal sealed class IconImage(IconArray target, Framebuffer framebuffer, PerFrame<GpuBuffer> views, PerFrame<GpuBuffer> models, ResourceSet[] viewSets) : IDisposable
{
    public IconArray Target { get; } = target;

    public Framebuffer Framebuffer { get; } = framebuffer;

    public ResourceSet ViewSet(int slot) => viewSets[slot];

    public GpuBuffer Model(int slot) => models[slot];

    public void Write(GraphicsDevice device, Matrix4x4 view, Matrix4x4 model)
    {
        device.UpdateBuffer(views.Current, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(ref view)));
        device.UpdateBuffer(models.Current, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(ref model)));
    }

    public void Dispose()
    {
        foreach (ResourceSet set in viewSets)
        {
            set.Dispose();
        }

        Framebuffer.Dispose();
        views.Dispose();
        models.Dispose();
        Target.Texture.Dispose();
    }
}
