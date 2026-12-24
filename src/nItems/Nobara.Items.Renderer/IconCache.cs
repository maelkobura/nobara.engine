// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.InteropServices;
using Nobara.Core;
using Nobara.Graphics;
using Nobara.Renderer;

namespace Nobara.Items.Renderer;

/// <summary>A texture array of icons, with its usage once the commands recorded so far run, and once those submitted do.</summary>
internal sealed class IconArray(Texture texture)
{
    private ResourceUsage _submittedUsage = ResourceUsage.Undefined;

    public Texture Texture { get; } = texture;

    public ResourceUsage Usage { get; set; } = ResourceUsage.Undefined;

    /// <summary>Keeps the usage that the last commands gave the texture, or the one before them when they were dropped.</summary>
    public void Settle(bool dropped)
    {
        if (dropped)
        {
            Usage = _submittedUsage;
        }
        else
        {
            _submittedUsage = Usage;
        }
    }
}

/// <summary>
/// The icons: the layers of texture arrays, drawn once, a few per frame, in a
/// pass before those of the user interfaces. The turning icons have an array of
/// one layer each, drawn in the same pass when they change.
/// </summary>
/// <remarks>
/// An icon is drawn in a layer of its own with a depth buffer that all share.
/// The pass is a compute pass for the graph, which gives framebuffers to
/// raster passes only: it begins a render pass for each icon itself, and
/// places the barriers of its textures.
/// </remarks>
internal sealed class IconCache : IRenderInsertion, IRenderPass, IDisposable
{
    /// <summary>The name of the pass.</summary>
    public const string PassName = "nobara.items.icons";

    /// <summary>The largest number of icons in one texture array.</summary>
    public const int LayersPerArray = 256;

    /// <summary>The largest size of a texture array, in bytes: an array is allocated whole, so one of large icons has fewer.</summary>
    public const int BytesPerArray = 16 << 20;

    private const int ViewSize = 64;
    private const int ViewStride = 256;
    private const PixelFormat DepthFormat = PixelFormat.Depth32Float;

    private static readonly VertexBufferLayout s_modelLayout = new(
        64,
        [
            new VertexAttribute(4, VertexFormat.Float4, 0),
            new VertexAttribute(5, VertexFormat.Float4, 16),
            new VertexAttribute(6, VertexFormat.Float4, 32),
            new VertexAttribute(7, VertexFormat.Float4, 48),
        ],
        VertexStepMode.Instance);

    private readonly GraphicsDevice _device;
    private readonly RenderShader _shader;
    private readonly int _perFrame;
    private readonly int _layersPerArray;
    private readonly Texture _provisional;
    private readonly Texture _depth;
    private readonly GpuBuffer _identity;
    private readonly ResourceLayout _viewLayout;
    private readonly PerFrame<GpuBuffer> _views;
    private readonly ResourceSet[][] _viewSets;
    private readonly List<IconArray> _arrays = [];
    private readonly Queue<ItemEntry> _queue = new();
    private readonly List<(ItemEntry Entry, IconArray Array, int Layer, Framebuffer Target)> _drawing = [];
    private readonly List<TurningItemIcon> _turning = [];
    private readonly List<TurningItemIcon> _turningDrawn = [];
    private readonly GraphicsPipeline?[] _pipelines = new GraphicsPipeline?[3];
    private int _pipelineVersion = -1;
    private int _layers;
    private ResourceUsage _depthUsage = ResourceUsage.Undefined;
    private ResourceUsage _submittedDepthUsage = ResourceUsage.Undefined;
    private CommandBuffer? _recorded;

    public IconCache(GraphicsDevice device, RenderShader shader, int size, int perFrame)
    {
        _device = device;
        _shader = shader;
        _perFrame = perFrame;
        Size = size;
        _layersPerArray = Math.Min(Math.Min(LayersPerArray, BytesPerArray / (size * size * 4)), device.Capabilities.MaxTextureArrayLayers);
        _provisional = device.CreateTexture(Array2D(1, TextureUsage.Sampled) with { Name = "nobara.items.icons.provisional" });
        device.UpdateTexture(_provisional, TextureRegion.Whole(_provisional), ProvisionalImage(size));
        _depth = device.CreateTexture(TextureDescription.Texture2D(DepthFormat, size, size, TextureUsage.DepthStencil) with { Name = "nobara.items.icons.depth" });
        _identity = device.CreateBuffer(new BufferDescription(64, BufferUsage.Vertex) { Name = "nobara.items.icons.model" });
        Matrix4x4 identity = Matrix4x4.Identity;
        device.UpdateBuffer(_identity, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(ref identity)));
        int binding = shader.Uniforms.Single(u => u.Name == "View").Binding;
        _viewLayout = device.CreateResourceLayout(new ResourceLayoutDescription([new ResourceLayoutEntry(binding, ResourceKind.UniformBuffer, ShaderStages.Vertex)]) { Name = "nobara.items.icons.view" });
        _views = new PerFrame<GpuBuffer>(device, slot => device.CreateBuffer(new BufferDescription(perFrame * ViewStride, BufferUsage.Uniform) { Name = $"nobara.items.icons.views.{slot}" }));
        _viewSets = [.. Enumerable.Range(0, _views.Count).Select(slot => Enumerable.Range(0, perFrame).Select(i =>
            device.CreateResourceSet(new ResourceSetDescription(_viewLayout, [BoundResource.Of(_views[slot], i * ViewStride, ViewSize)]) { Name = $"nobara.items.icons.view.{slot}.{i}" })).ToArray())];
    }

    public int Size { get; }

    public int Ready { get; private set; }

    public int Pending => _queue.Count;

    public int Drawn { get; private set; }

    public int ArrayCount => _arrays.Count;

    /// <summary>Gives an icon to an item, with the provisional image until the icon is drawn.</summary>
    public ItemIcon Request(ItemEntry entry)
    {
        entry.Icon = new ItemIcon(entry.Mesh.Item, _provisional);
        Redraw(entry);
        return entry.Icon;
    }

    /// <summary>Has the icon of an item drawn again, if it was asked for; it keeps its image until then.</summary>
    public void Redraw(ItemEntry entry)
    {
        if (entry.Icon is not null && !entry.IsQueued)
        {
            entry.IsQueued = true;
            _queue.Enqueue(entry);
        }
    }

    /// <summary>Creates a turning icon, drawn from the next frame on.</summary>
    public TurningItemIcon CreateTurning(ItemVisuals visuals, ItemEntry entry, ItemIcon still)
    {
        const string Name = "nobara.items.icons.turning";
        Texture texture = _device.CreateTexture(Array2D(1, TextureUsage.RenderTarget | TextureUsage.Sampled) with { Name = Name });
        Framebuffer framebuffer = _device.CreateFramebuffer(new FramebufferDescription([new FramebufferAttachment(texture)], new FramebufferAttachment(_depth)) { Name = Name });
        var views = new PerFrame<GpuBuffer>(_device, slot => _device.CreateBuffer(new BufferDescription(ViewSize, BufferUsage.Uniform) { Name = $"{Name}.view.{slot}" }));
        var models = new PerFrame<GpuBuffer>(_device, slot => _device.CreateBuffer(new BufferDescription(ViewSize, BufferUsage.Vertex) { Name = $"{Name}.model.{slot}" }));
        ResourceSet[] sets = [.. Enumerable.Range(0, views.Count).Select(slot =>
            _device.CreateResourceSet(new ResourceSetDescription(_viewLayout, [BoundResource.Of(views[slot])]) { Name = $"{Name}.view.{slot}" }))];
        var icon = new TurningItemIcon(visuals, this, entry, still, new IconImage(new IconArray(texture), framebuffer, views, models, sets));
        _turning.Add(icon);
        return icon;
    }

    /// <summary>Forgets a turning icon that is disposed.</summary>
    public void Remove(TurningItemIcon icon) => _turning.Remove(icon);

    // The graph is kept from frame to frame: the pass is always there, and does nothing when no icon waits.
    public void Build(RenderGraphBuilder graph, in RenderInsertionPoint point) =>
        graph.AddComputePass(PassName, this).KeepAlive();

    public void Prepare(RenderPassContext context)
    {
        int again = Settle(context.Commands);
        for (int i = 0; i < again; i++)
        {
            (ItemEntry entry, IconArray array, int layer, _) = _drawing[i];
            _drawing[i] = (entry, array, layer, Target(entry, array, layer, i));
        }

        while (_drawing.Count < _perFrame && _queue.TryDequeue(out ItemEntry? entry))
        {
            (IconArray array, int layer) = entry.Array is { } known ? (known, entry.Icon!.Layer) : NextLayer();
            _drawing.Add((entry, array, layer, Target(entry, array, layer, _drawing.Count)));
            entry.IsQueued = false;
        }

        foreach (TurningItemIcon icon in _turning)
        {
            if (icon.Prepare(_device))
            {
                _turningDrawn.Add(icon);
            }
        }
    }

    // nRenderer drops the commands of a frame in which a pass fails, and records the next frame in another
    // buffer: the icons of the dropped frame were not drawn. They are drawn again before anything samples them.
    private int Settle(CommandBuffer commands)
    {
        bool dropped = _recorded is { IsRecording: true } && !ReferenceEquals(_recorded, commands);
        _recorded = null;
        if (dropped)
        {
            _depthUsage = _submittedDepthUsage;
        }
        else
        {
            _submittedDepthUsage = _depthUsage;
        }

        foreach ((_, IconArray array, _, _) in _drawing)
        {
            array.Settle(dropped);
        }

        foreach (TurningItemIcon icon in _turningDrawn)
        {
            icon.Image.Target.Settle(dropped);
            if (dropped)
            {
                icon.Forget();
            }
        }

        _turningDrawn.Clear();

        if (!dropped)
        {
            _drawing.Clear();
        }

        return _drawing.Count;
    }

    private Framebuffer Target(ItemEntry entry, IconArray array, int layer, int index)
    {
        Matrix4x4 view = entry.IconView;
        _device.UpdateBuffer(_views.Current, index * ViewStride, MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(ref view)));
        return _device.CreateFramebuffer(new FramebufferDescription([new FramebufferAttachment(array.Texture, 0, layer)], new FramebufferAttachment(_depth)) { Name = "nobara.items.icon" });
    }

    public void Execute(RenderPassContext context)
    {
        CommandBuffer commands = context.Commands;
        if (_drawing.Count == 0 && _turningDrawn.Count == 0)
        {
            return;
        }

        _recorded = commands;
        if (_depthUsage != ResourceUsage.DepthWrite)
        {
            commands.Barrier(_depth, _depthUsage, ResourceUsage.DepthWrite);
            _depthUsage = ResourceUsage.DepthWrite;
        }

        for (int i = 0; i < _drawing.Count; i++)
        {
            (ItemEntry entry, IconArray array, int layer, Framebuffer target) = _drawing[i];
            ItemIcon icon = entry.Icon!;

            Draw(commands, array, target, entry.IconParts, _viewSets[context.FrameIndex][i], _identity);
            target.Dispose();
            if (!icon.IsReady)
            {
                entry.Array = array;
                icon.Texture = array.Texture;
                icon.Layer = layer;
                icon.IsReady = true;
                Ready++;
            }

            icon.Version++;
            Drawn++;
        }

        foreach (TurningItemIcon icon in _turningDrawn)
        {
            IconImage image = icon.Image;
            Draw(commands, image.Target, image.Framebuffer, icon.Look.Parts, image.ViewSet(context.FrameIndex), image.Model(context.FrameIndex));
            icon.Drawn();
        }
    }

    private void Draw(CommandBuffer commands, IconArray array, Framebuffer target, List<IconPart> parts, ResourceSet view, GpuBuffer model)
    {
        commands.Barrier(array.Texture, array.Usage, ResourceUsage.ColorTarget);
        commands.BeginRenderPass(target, new RenderPassDescription { ClearColor = new ColorF(0, 0, 0, 0), ClearDepth = Camera.ClearDepth });
        commands.SetViewport(new Viewport(0, 0, Size, Size));
        commands.SetScissor(new PixelRect(0, 0, Size, Size));
        foreach (IconPart part in parts)
        {
            commands.SetPipeline(PipelineFor(part.Material.Mode));
            commands.SetResourceSet(0, view);
            commands.SetResourceSet(1, part.Material.ResourceSet!);
            commands.SetVertexBuffer(0, part.Mesh.VertexBuffer);
            commands.SetVertexBuffer(1, model);
            commands.SetIndexBuffer(part.Mesh.IndexBuffer, IndexFormat.UInt32);
            commands.DrawIndexed(part.IndexCount, 1, part.FirstIndex);
        }

        commands.EndRenderPass();
        commands.Barrier(array.Texture, ResourceUsage.ColorTarget, ResourceUsage.Sampled);
        array.Usage = ResourceUsage.Sampled;
    }

    public void Dispose()
    {
        DisposePipelines();
        foreach (TurningItemIcon icon in _turning)
        {
            icon.Release();
        }

        _turning.Clear();
        foreach (ResourceSet set in _viewSets.SelectMany(s => s))
        {
            set.Dispose();
        }

        _views.Dispose();
        _viewLayout.Dispose();
        _identity.Dispose();
        _depth.Dispose();
        _provisional.Dispose();
        foreach (IconArray array in _arrays)
        {
            array.Texture.Dispose();
        }
    }

    // A dim square, at half its alpha, with multiplied colors as those of icons.
    private static byte[] ProvisionalImage(int size)
    {
        var texels = new byte[size * size * 4];
        int margin = size / 4;
        for (int y = margin; y < size - margin; y++)
        {
            for (int x = margin; x < size - margin; x++)
            {
                int i = ((y * size) + x) * 4;
                texels[i] = texels[i + 1] = texels[i + 2] = 64;
                texels[i + 3] = 128;
            }
        }

        return texels;
    }

    private TextureDescription Array2D(int layers, TextureUsage usage) =>
        TextureDescription.Texture2D(PixelFormat.Rgba8UnormSrgb, Size, Size, usage) with { Dimension = TextureDimension.Texture2DArray, DepthOrLayers = layers };

    private (IconArray Array, int Layer) NextLayer()
    {
        int layer = _layers++ % _layersPerArray;
        if (layer == 0)
        {
            _arrays.Add(new IconArray(_device.CreateTexture(Array2D(_layersPerArray, TextureUsage.RenderTarget | TextureUsage.Sampled) with { Name = $"nobara.items.icons.{_arrays.Count}" })));
        }

        return (_arrays[^1], layer);
    }

    private GraphicsPipeline PipelineFor(MaterialMode mode)
    {
        if (_pipelineVersion != _shader.Version)
        {
            DisposePipelines();
            _pipelineVersion = _shader.Version;
        }

        if (_pipelines[(int)mode] is { } pipeline)
        {
            return pipeline;
        }

        if (!_shader.TryGetProgram(ItemMaterials.VariantOf(mode), out ShaderProgram? program))
        {
            throw new InvalidOperationException($"The shader '{_shader.ObjectId}' has no variant '{ItemMaterials.VariantOf(mode)}'.");
        }

        bool transparent = mode == MaterialMode.Transparent;
        return _pipelines[(int)mode] = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "nobara.items.icons." + mode,
            VertexShader = program.Vertex!,
            FragmentShader = program.Fragment,
            VertexBuffers = [RenderMesh.VertexLayout, s_modelLayout],
            ResourceLayouts = [_viewLayout, _shader.MaterialLayout!],

            // The view puts the top of the icon in the first row, which mirrors the triangles.
            Rasterizer = new RasterizerState { CullMode = mode == MaterialMode.Cutout ? CullMode.None : CullMode.Back, FrontFace = FrontFace.Clockwise },
            Depth = new DepthState { TestEnabled = true, WriteEnabled = !transparent, Compare = Camera.DepthCompare },
            Blend = transparent ? BlendState.AlphaBlend : BlendState.Opaque,
            Outputs = new OutputDescription([PixelFormat.Rgba8UnormSrgb], DepthFormat),
        });
    }

    private void DisposePipelines()
    {
        for (int i = 0; i < _pipelines.Length; i++)
        {
            _pipelines[i]?.Dispose();
            _pipelines[i] = null;
        }
    }
}
