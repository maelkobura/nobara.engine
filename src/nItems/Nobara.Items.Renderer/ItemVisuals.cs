// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Items;
using Nobara.Renderer;

namespace Nobara.Items.Renderer;

/// <summary>A part of an icon: triangles of a mesh, and a material of the shader of items.</summary>
internal readonly record struct IconPart(RenderMesh Mesh, int FirstIndex, int IndexCount, RenderMaterial Material);

/// <summary>What is known of an item: its look, once made, and its icon, once asked for.</summary>
internal sealed class ItemEntry(ItemType item)
{
    public ItemMesh Mesh { get; } = new(item);

    public ItemIcon? Icon { get; set; }

    /// <summary>Gets or sets the array that holds the icon, once drawn.</summary>
    public IconArray? Array { get; set; }

    /// <summary>Gets or sets whether the look was made.</summary>
    public bool IsMade { get; set; }

    /// <summary>Gets or sets whether the icon waits to be drawn.</summary>
    public bool IsQueued { get; set; }

    /// <summary>Gets or sets what the look was made from, to notice a hot reload.</summary>
    public LookSource Source { get; set; }

    /// <summary>Gets the parts of the icon, in the order they are drawn.</summary>
    public List<IconPart> IconParts { get; } = [];

    public Matrix4x4 IconView { get; set; }

    /// <summary>Gets or sets how the item is drawn while it turns, once a turning icon shows it.</summary>
    public TurningLook? Turning { get; set; }

    /// <summary>Gets the resources that the look comes from, whose versions tell a hot reload.</summary>
    public List<RenderTexture> Textures { get; } = [];

    public List<RenderMaterial> Materials { get; } = [];

    /// <summary>Gets or sets the mesh that the module made for the item, updated when its look is made again.</summary>
    public RenderMesh? Owned { get; set; }
}

/// <summary>What a look was made from: the declaration of the item, and the sum of the versions of its resources.</summary>
internal readonly record struct LookSource(ItemVisual Visual, bool IsBlock, uint State, long Versions);

/// <summary>The implementation of <see cref="IItemVisuals"/>: it chooses the look of each item, and makes it once.</summary>
internal sealed class ItemVisuals : IItemVisuals, IRenderExtractor
{
    /// <summary>The identifier of the texture of the items that no module defines.</summary>
    public const string PlaceholderTexture = "texture:nobara.items.renderer.placeholder";

    // What the shader of items multiplies the linear colors of a face turned to +Z by.
    private static readonly float s_frontShade = MathF.Pow(0.8f, 2.2f);

    private readonly ModuleContext _context;
    private IRenderResources _resources = null!;
    private ItemMaterials _materials = null!;
    private BlockLooks? _blocks;
    private IconCache _icons = null!;
    private ItemEntry?[] _entries = [];
    private ItemType _placeholder = null!;
    private RenderMesh _flat = null!;
    private float _thickness;
    private float _threshold;
    private int _made;
    private bool _started;

    public ItemVisuals(ModuleContext context)
    {
        _context = context;
    }

    public int IconSize => Started()._icons.Size;

    public ItemVisualStatistics Statistics => _started ? new(_made, _icons.Ready, _icons.Pending, _icons.Drawn, _icons.ArrayCount) : default;

    /// <summary>Gets the items, once started.</summary>
    public IReadOnlyList<ItemType> Items { get; private set; } = [];

    /// <summary>Starts the service, once nItems and nRenderer have.</summary>
    public void Start(IItemRegistry items, IRenderResources resources, BlockLooks? blocks, IconCache icons, ItemMaterials materials)
    {
        _resources = resources;
        _blocks = blocks;
        _icons = icons;
        _materials = materials;
        _placeholder = items.Placeholder;
        _entries = new ItemEntry?[items.Items.Count];
        _thickness = (float)_context.Settings.GetFloat(ItemsRendererSettings.SpriteThickness);
        _threshold = (float)_context.Settings.GetFloat(ItemsRendererSettings.AlphaThreshold);
        _flat = resources.CreateMesh(new MeshDescription
        {
            Name = "nobara.items.renderer/flat",
            Positions = new Vector3[] { new(-0.5f, -0.5f, 0), new(0.5f, -0.5f, 0), new(0.5f, 0.5f, 0), new(-0.5f, 0.5f, 0) },
            TextureCoordinates = new Vector2[] { new(0, 1), new(1, 1), new(1, 0), new(0, 0) },
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
            Parts = [new MeshPartDescription("sprite", 0, 6, null)],
        });
        Items = items.Items;
        _started = true;
    }

    public void Stop() => _started = false;

    public ItemMesh GetMesh(ItemType item) => Entry(item).Mesh;

    public ItemIcon GetIcon(ItemType item)
    {
        ItemEntry entry = Entry(item);
        return entry.Icon ?? _icons.Request(entry);
    }

    public TurningItemIcon CreateTurningIcon(ItemType item)
    {
        ItemEntry entry = Entry(item);
        return _icons.CreateTurning(this, entry, GetIcon(item));
    }

    /// <summary>Gets how an item is drawn while it turns; a hot reload that changes the item gives another object.</summary>
    internal TurningLook TurningLookOf(ItemEntry entry) => entry.Turning ??= MakeTurning(entry);

    /// <summary>In development mode, notices at each frame the looks whose resources a hot reload changed, and makes them again.</summary>
    public void Extract(RenderExtraction extraction)
    {
        for (int i = 0; i < _entries.Length; i++)
        {
            if (_entries[i] is { } entry && entry.Source != SourceOf(entry))
            {
                Make(entry);
                entry.Mesh.Version++;
                _icons.Redraw(entry);
            }
        }
    }

    /// <summary>Gets what is known of an item, and makes its look the first time.</summary>
    internal ItemEntry Entry(ItemType item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Started()._entries[item.Index] is { } entry ? entry : Add(item);
    }

    private ItemEntry Add(ItemType item)
    {
        var entry = new ItemEntry(item);
        Make(entry);
        _entries[item.Index] = entry;
        _made++;
        return entry;
    }

    private ItemVisuals Started() => _started ? this : throw new InvalidOperationException("The look of items is available from the start of nItems.Renderer until it stops: depend on nobara.items.renderer, and ask from Start on.");

    // The model of the item, else the block it places, else its sprite.
    private void Make(ItemEntry entry)
    {
        ItemType item = entry.Mesh.Item;
        entry.IconParts.Clear();
        entry.Turning = null;
        entry.Textures.Clear();
        entry.Materials.Clear();
        entry.Mesh.Look = ItemLook.None;
        entry.Mesh.Mesh = null;
        if (item.Visual.Kind == ItemVisualKind.Model)
        {
            MakeModel(entry, item);
        }
        else if (_blocks is not null && _blocks.TryGetState(item, out uint state))
        {
            MakeBlock(entry, item, state);
        }
        else if (item.Visual.Kind == ItemVisualKind.Sprite)
        {
            MakeSprite(entry, item, item.Visual.Reference);
        }
        else if (item == _placeholder)
        {
            MakeSprite(entry, item, PlaceholderTexture);
        }
        else
        {
            Warn(item, "it declares no <Visual>, and nothing shows the block it may place: a block item without <Visual> needs nVoxel.Renderer (nobara.voxel.renderer)");
        }

        if (entry.Mesh.Mesh is null)
        {
            // An icon that shows that the look is missing.
            MakeSpriteIcon(entry, _resources.GetTexture(PlaceholderTexture));
        }

        entry.IconParts.Sort(static (a, b) => a.Material.Mode.CompareTo(b.Material.Mode));
        entry.IsMade = true;
        entry.Source = SourceOf(entry);
    }

    private void MakeModel(ItemEntry entry, ItemType item)
    {
        if (!_resources.TryGetMesh(item.Visual.Reference, out RenderMesh? mesh))
        {
            Warn(item, $"no module provides its model '{item.Visual.Reference}'");
            return;
        }

        entry.Mesh.Look = ItemLook.Model;
        entry.Mesh.Mesh = mesh;
        foreach (Submesh part in mesh.Submeshes)
        {
            if (part.Material is { } material)
            {
                entry.Materials.Add(material);
                entry.Textures.AddRange(material.Textures.Values);
            }

            entry.IconParts.Add(new IconPart(mesh, part.FirstIndex, part.IndexCount, _materials.ForIcon(part.Material)));
        }

        entry.IconView = IconFraming.Frame(ItemLook.Model, mesh.BoundsMin, mesh.BoundsMax);
    }

    private void MakeBlock(ItemEntry entry, ItemType item, uint state)
    {
        IReadOnlyList<BlockLookPart> looks = _blocks!.Mesh(state);
        if (looks.Count == 0)
        {
            Warn(item, "its block has no geometry");
            return;
        }

        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var textureCoordinates = new List<Vector2>();
        var indices = new List<uint>();
        var parts = new List<MeshPartDescription>();
        foreach (BlockLookPart look in looks)
        {
            RenderTexture texture = _resources.TextureArrays[look.Texture.Array].Textures[look.Texture.Layer];
            entry.Textures.Add(texture);
            uint first = (uint)positions.Count;
            int firstIndex = indices.Count;
            foreach (Vector3 position in look.Positions.Span)
            {
                positions.Add(position - new Vector3(0.5f));
            }

            normals.AddRange(look.Normals.Span);
            textureCoordinates.AddRange(look.TextureCoordinates.Span);
            foreach (uint index in look.Indices.Span)
            {
                indices.Add(first + index);
            }

            parts.Add(new MeshPartDescription($"part{parts.Count}", firstIndex, look.Indices.Length, _materials.Get(texture, look.Mode, new Vector4(look.Tint, 1), 0.5f, shaded: true)));
        }

        RenderMesh mesh = Own(entry, new MeshDescription
        {
            Name = "nobara.items.renderer/" + item.ObjectId,
            Positions = positions.ToArray(),
            Normals = normals.ToArray(),
            TextureCoordinates = textureCoordinates.ToArray(),
            Indices = indices.ToArray(),
            Parts = parts,
        });
        entry.Mesh.Look = ItemLook.Block;
        entry.Mesh.Mesh = mesh;
        entry.IconParts.AddRange(mesh.Submeshes.Select(p => new IconPart(mesh, p.FirstIndex, p.IndexCount, p.Material!)));
        entry.IconView = IconFraming.Frame(ItemLook.Block, mesh.BoundsMin, mesh.BoundsMax);
    }

    private void MakeSprite(ItemEntry entry, ItemType item, string reference)
    {
        if (!_resources.TryGetTexture(reference, out RenderTexture? texture))
        {
            Warn(item, $"no module provides its sprite '{reference}'");
            return;
        }

        entry.Textures.Add(texture);
        if (SpriteExtruder.Extrude(texture.Texels.Span, texture.Array.Width, texture.Array.Height, _threshold, _thickness) is not { } sprite)
        {
            Warn(item, $"its sprite '{reference}' has no opaque texel");
            return;
        }

        entry.Mesh.Look = ItemLook.Sprite;
        entry.Mesh.Mesh = Own(entry, new MeshDescription
        {
            Name = "nobara.items.renderer/" + item.ObjectId,
            Positions = sprite.Positions,
            Normals = sprite.Normals,
            TextureCoordinates = sprite.TextureCoordinates,
            Indices = sprite.Indices,
            Parts = [new MeshPartDescription("sprite", 0, sprite.Indices.Length, _materials.Get(texture, MaterialMode.Cutout, Vector4.One, _threshold, shaded: true))],
        });
        MakeSpriteIcon(entry, texture);
    }

    // The image itself, flat, with its partial alpha; a texture that is not square keeps its proportions.
    private void MakeSpriteIcon(ItemEntry entry, RenderTexture texture)
    {
        entry.IconParts.Add(new IconPart(_flat, 0, 6, _materials.Get(texture, MaterialMode.Transparent, Vector4.One, _threshold, shaded: false)));
        float longest = Math.Max(texture.Array.Width, texture.Array.Height);
        entry.IconView = Matrix4x4.CreateScale(texture.Array.Width / longest, texture.Array.Height / longest, 1)
            * IconFraming.Frame(ItemLook.Sprite, new Vector3(-0.5f, -0.5f, 0), new Vector3(0.5f, 0.5f, 0));
    }

    // A sprite turns with its thickness: flat, it would vanish from the side. The colors make up for the shade of
    // its front, so that it does not darken when it starts to turn. The checker of a missing look does not turn.
    private TurningLook MakeTurning(ItemEntry entry)
    {
        if (entry.Mesh.Mesh is not { } mesh)
        {
            return new TurningLook([.. entry.IconParts], entry.IconView, Vector3.Zero, Turns: false);
        }

        List<IconPart> parts = [.. entry.IconParts];
        if (entry.Mesh.Look == ItemLook.Sprite)
        {
            var color = new Vector4(new Vector3(1 / s_frontShade), 1);
            RenderMaterial material = _materials.Get(entry.Textures[0], MaterialMode.Cutout, color, _threshold, shaded: true);
            parts = [new IconPart(mesh, 0, mesh.IndexCount, material)];
        }

        Matrix4x4 view = IconFraming.FrameTurning(entry.Mesh.Look, mesh.BoundsMin, mesh.BoundsMax, out Vector3 pivot);
        return new TurningLook(parts, view, pivot, Turns: true);
    }

    // The mesh keeps its identity when a hot reload changes it: the objects made of it follow.
    private RenderMesh Own(ItemEntry entry, MeshDescription description)
    {
        if (entry.Owned is { } mesh)
        {
            _resources.UpdateMesh(mesh, description);
            return mesh;
        }

        return entry.Owned = _resources.CreateMesh(description);
    }

    // Versions only grow: a sum changes with any of them.
    private LookSource SourceOf(ItemEntry entry)
    {
        ItemType item = entry.Mesh.Item;
        uint state = 0;
        bool isBlock = _blocks is not null && _blocks.TryGetState(item, out state);
        long versions = _materials.Shader.Version;
        if (isBlock)
        {
            versions += _blocks!.Version;
        }

        if (entry.Mesh is { Look: ItemLook.Model, Mesh: { } model })
        {
            versions += model.Version;
        }

        foreach (RenderTexture texture in entry.Textures)
        {
            versions += texture.Version;
        }

        foreach (RenderMaterial material in entry.Materials)
        {
            versions += material.Version;
        }

        return new LookSource(item.Visual, isBlock, state, versions);
    }

    private void Warn(ItemType item, string reason) => _context.Logger.Warning($"Item '{item.ObjectId}' ({item.Source}) shows nothing: {reason}.");
}
