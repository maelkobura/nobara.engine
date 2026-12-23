// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using Nobara.Graphics;
using Nobara.Renderer;

namespace Nobara.Debug;

/// <summary>
/// Draws the frame of Dear ImGui at the insertion point of the user interface,
/// with the shader of nDebug: it asks <see cref="DebugUi"/> to build the frame
/// before the render pass begins, uploads the draw lists, then draws each
/// command with its clip rectangle.
/// </summary>
internal sealed class ImGuiPass : IRenderInsertion, IRenderPass, IDisposable
{
    /// <summary>The name of the pass.</summary>
    public const string PassName = "nobara.debug.ui";

    /// <summary>The identifier of the shader of the pass.</summary>
    public const string ShaderId = "shader:nobara.debug.imgui";

    /// <summary>The identifier that Dear ImGui gives to the font atlas in its draw commands.</summary>
    public const nint AtlasId = 1;

    // The variants of the shader that draw an image rather than the font atlas.
    private const string ImageVariant = "Image";
    private const string ImageArrayVariant = "ImageArray";

    // What the first instance of a draw tells the shader about an image, above the number of its layer.
    private const int Premultiplied = 1 << 16;
    private const int EncodeSrgb = 1 << 17;

    private const int VertexSize = 20;
    private const int UniformSize = 80;
    private const int MinimumBufferSize = 64 * 1024;

    private readonly DebugUi _ui;
    private readonly List<DrawCommand> _commands = [];
    private readonly List<(string Variant, PixelFormat[] Colors, GraphicsPipeline Pipeline)> _pipelines = [];

    // The images of the frame, by identifier from AtlasId + 1, and the resource sets of their textures.
    private readonly List<DebugImage> _images = [];
    private readonly Dictionary<Texture, ImageSets> _imageSets = [];
    private readonly List<Texture> _unused = [];
    private long _frame;
    private GraphicsDevice? _device;
    private RenderShader? _shader;
    private Sampler? _sampler;
    private ResourceLayout? _layout;
    private PerFrame<GpuBuffer>? _uniforms;
    private ResourceSet?[] _sets = [];
    private GpuBuffer?[] _vertices = [];
    private GpuBuffer?[] _indices = [];
    private Texture? _atlas;
    private int _shaderVersion = -1;
    private bool _draws;
    private Vector2 _displayPos;
    private Vector2 _scale = Vector2.One;

    public ImGuiPass(DebugUi ui)
    {
        _ui = ui;
    }

    /// <summary>Gets the number of draw commands of the last frame, for tests.</summary>
    internal int CommandCount => _draws ? _commands.Count : 0;

    /// <summary>Gets the font atlas on the GPU, for tests.</summary>
    internal Texture? Atlas => _atlas;

    /// <summary>Creates the GPU objects that do not depend on the target.</summary>
    public void Start(GraphicsDevice device, IRenderResources resources)
    {
        _device = device;
        _shader = resources.GetShader(ShaderId);
        _sampler = device.CreateSampler(new SamplerDescription
        {
            MipFilter = FilterMode.Nearest,
            AddressU = AddressMode.ClampToEdge,
            AddressV = AddressMode.ClampToEdge,
            AddressW = AddressMode.ClampToEdge,
            Name = "nobara.debug.atlas",
        });
        _uniforms = new PerFrame<GpuBuffer>(device, slot => device.CreateBuffer(new BufferDescription(UniformSize, BufferUsage.Uniform) { Name = $"nobara.debug.frame.{slot}" }));
        _sets = new ResourceSet?[device.FramesInFlight];
        _vertices = new GpuBuffer?[device.FramesInFlight];
        _indices = new GpuBuffer?[device.FramesInFlight];
    }

    /// <summary>Uploads the font atlas, in RGBA 8 bits, and replaces the previous one.</summary>
    public void UploadAtlas(ReadOnlySpan<byte> pixels, int width, int height)
    {
        GraphicsDevice device = _device!;
        _atlas?.Dispose();
        _atlas = device.CreateTexture(TextureDescription.Texture2D(PixelFormat.Rgba8Unorm, width, height, TextureUsage.Sampled) with { Name = "nobara.debug.atlas" });
        device.UpdateTexture(_atlas, TextureRegion.Whole(_atlas), pixels);
        ForgetSets();
    }

    /// <summary>Gives an identifier to an image, for the frame that is built.</summary>
    public nint AddImage(Texture texture, int layer, bool premultiplied)
    {
        if (texture.IsDisposed || texture.Dimension is not (TextureDimension.Texture2D or TextureDimension.Texture2DArray) || (texture.Usage & TextureUsage.Sampled) == 0)
        {
            throw new ArgumentException($"A debug window shows a 2D texture or a layer of an array, with the usage {nameof(TextureUsage.Sampled)}; '{texture.Name}' is not one, or is destroyed.", nameof(texture));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(layer);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layer, texture.DepthOrLayers);
        _images.Add(new DebugImage(texture, layer | (premultiplied ? Premultiplied : 0)));
        return AtlasId + _images.Count;
    }

    public void Build(RenderGraphBuilder graph, in RenderInsertionPoint point) =>
        graph.AddRasterPass(PassName, this).Color(point.Color);

    public unsafe void Prepare(RenderPassContext context)
    {
        Framebuffer framebuffer = context.Framebuffer!;
        _images.Clear();
        _frame++;
        _draws = _device is not null && _ui.BuildFrame(framebuffer.Width, framebuffer.Height);
        _commands.Clear();
        if (!_draws)
        {
            ForgetUnusedImages();
            return;
        }

        ImDrawDataPtr data = ImGui.GetDrawData();
        if (data.TotalVtxCount == 0)
        {
            _draws = false;
            ForgetUnusedImages();
            return;
        }

        int slot = context.FrameIndex;
        GpuBuffer vertices = Ensure(_vertices, slot, (long)data.TotalVtxCount * VertexSize, BufferUsage.Vertex, "nobara.debug.vertices");
        GpuBuffer indices = Ensure(_indices, slot, (long)data.TotalIdxCount * sizeof(ushort), BufferUsage.Index, "nobara.debug.indices");
        int vertexOffset = 0;
        int indexOffset = 0;
        for (int i = 0; i < data.CmdListsCount; i++)
        {
            ImDrawListPtr list = data.CmdLists[i];
            _device!.UpdateBuffer(vertices, (long)vertexOffset * VertexSize, new ReadOnlySpan<byte>((void*)list.VtxBuffer.Data, list.VtxBuffer.Size * VertexSize));
            _device.UpdateBuffer(indices, (long)indexOffset * sizeof(ushort), new ReadOnlySpan<byte>((void*)list.IdxBuffer.Data, list.IdxBuffer.Size * sizeof(ushort)));
            for (int c = 0; c < list.CmdBuffer.Size; c++)
            {
                ImDrawCmdPtr command = list.CmdBuffer[c];
                if (command.UserCallback == IntPtr.Zero && command.ElemCount > 0)
                {
                    _commands.Add(new DrawCommand(command.ClipRect, (int)command.ElemCount, indexOffset + (int)command.IdxOffset, vertexOffset + (int)command.VtxOffset, (int)(command.GetTexID() - AtlasId) - 1));
                }
            }

            vertexOffset += list.VtxBuffer.Size;
            indexOffset += list.IdxBuffer.Size;
        }

        if (_shaderVersion != _shader!.Version)
        {
            CreateLayout();
        }

        _sets[slot] ??= CreateSet(slot, _atlas!);
        BindImages(slot);
        var uniforms = new FrameUniforms(Projection(data.DisplayPos, data.DisplaySize), DecodesSrgb(framebuffer.ColorFormats[0]) ? 1 : 0);
        _device!.UpdateBuffer(_uniforms!.Current, 0, MemoryMarshal.AsBytes(new ReadOnlySpan<FrameUniforms>(ref uniforms)));
        _displayPos = data.DisplayPos;
        _scale = data.FramebufferScale;
    }

    public void Execute(RenderPassContext context)
    {
        if (!_draws || _commands.Count == 0)
        {
            return;
        }

        Framebuffer framebuffer = context.Framebuffer!;
        int slot = context.FrameIndex;
        CommandBuffer commands = context.Commands;
        commands.SetViewport(new Viewport(0, 0, framebuffer.Width, framebuffer.Height));
        int encode = DecodesSrgb(framebuffer.ColorFormats[0]) ? 0 : EncodeSrgb;
        GraphicsPipeline? bound = null;
        ResourceSet? boundSet = null;
        foreach (DrawCommand draw in _commands)
        {
            // From the top-left corner of the display, in logical units, to pixels from the bottom-left corner of the target.
            float left = Math.Max(0, (draw.Clip.X - _displayPos.X) * _scale.X);
            float top = Math.Max(0, (draw.Clip.Y - _displayPos.Y) * _scale.Y);
            float right = Math.Min(framebuffer.Width, (draw.Clip.Z - _displayPos.X) * _scale.X);
            float bottom = Math.Min(framebuffer.Height, (draw.Clip.W - _displayPos.Y) * _scale.Y);
            if (right <= left || bottom <= top)
            {
                continue;
            }

            commands.SetScissor(new PixelRect((int)left, framebuffer.Height - (int)bottom, (int)(right - left), (int)(bottom - top)));
            DebugImage? image = draw.Image >= 0 && draw.Image < _images.Count ? _images[draw.Image] : null;
            GraphicsPipeline pipeline = PipelineFor(framebuffer, image switch
            {
                null => string.Empty,
                { Texture.Dimension: TextureDimension.Texture2DArray } => ImageArrayVariant,
                _ => ImageVariant,
            });
            if (pipeline != bound)
            {
                commands.SetPipeline(pipeline);
                commands.SetVertexBuffer(0, _vertices[slot]!);
                commands.SetIndexBuffer(_indices[slot]!, IndexFormat.UInt16);
                bound = pipeline;
                boundSet = null;
            }

            ResourceSet set = image is { } shown ? _imageSets[shown.Texture].Sets[slot]! : _sets[slot]!;
            if (set != boundSet)
            {
                commands.SetResourceSet(0, set);
                boundSet = set;
            }

            commands.DrawIndexed(draw.Count, 1, draw.FirstIndex, draw.BaseVertex, image is { } options ? options.Options | encode : 0);
        }
    }

    public void Dispose()
    {
        DisposePipelines();
        ForgetSets();
        foreach (GpuBuffer? buffer in _vertices)
        {
            buffer?.Dispose();
        }

        foreach (GpuBuffer? buffer in _indices)
        {
            buffer?.Dispose();
        }

        _layout?.Dispose();
        _uniforms?.Dispose();
        _atlas?.Dispose();
        _sampler?.Dispose();
    }

    /// <summary>Whether the shader decodes the sRGB colors of Dear ImGui: the target encodes linear colors itself, or keeps linear values.</summary>
    internal static bool DecodesSrgb(PixelFormat format) => format is not (PixelFormat.R8Unorm or PixelFormat.Rg8Unorm or PixelFormat.Rgba8Unorm);

    /// <summary>The orthographic projection of the display: its top-left corner at the top-left of the target.</summary>
    internal static Matrix4x4 Projection(Vector2 position, Vector2 size)
    {
        float left = position.X;
        float right = position.X + size.X;
        float top = position.Y;
        float bottom = position.Y + size.Y;
        return new Matrix4x4(
            2 / (right - left), 0, 0, 0,
            0, 2 / (top - bottom), 0, 0,
            0, 0, -1, 0,
            (right + left) / (left - right), (top + bottom) / (bottom - top), 0, 1);
    }

    private GpuBuffer Ensure(GpuBuffer?[] buffers, int slot, long size, BufferUsage usage, string name)
    {
        if (buffers[slot] is { } buffer && buffer.Size >= size)
        {
            return buffer;
        }

        long capacity = Math.Max(MinimumBufferSize, buffers[slot] is { } old ? Math.Max(size, old.Size * 2) : size);
        buffers[slot]?.Dispose();
        buffers[slot] = _device!.CreateBuffer(new BufferDescription(capacity, usage) { Name = $"{name}.{slot}" });
        return buffers[slot]!;
    }

    private ResourceSet CreateSet(int slot, Texture texture) =>
        _device!.CreateResourceSet(new ResourceSetDescription(_layout!, [BoundResource.Of(_uniforms![slot]), BoundResource.Of(texture, _sampler!)]) { Name = $"nobara.debug.{slot}" });

    // The sets of an image live while windows show it at every frame.
    private void BindImages(int slot)
    {
        foreach (DebugImage image in _images)
        {
            if (!_imageSets.TryGetValue(image.Texture, out ImageSets? sets))
            {
                sets = new ImageSets(new ResourceSet?[_sets.Length]);
                _imageSets.Add(image.Texture, sets);
            }

            sets.Sets[slot] ??= CreateSet(slot, image.Texture);
            sets.LastFrame = _frame;
        }

        ForgetUnusedImages();
    }

    // A set refers to its texture: one that a window stopped showing is let go.
    private void ForgetUnusedImages()
    {
        foreach ((Texture texture, ImageSets sets) in _imageSets)
        {
            if (sets.LastFrame != _frame)
            {
                sets.Dispose();
                _unused.Add(texture);
            }
        }

        foreach (Texture texture in _unused)
        {
            _imageSets.Remove(texture);
        }

        _unused.Clear();
    }

    // The layout and the pipelines follow the shader when a hot reload changes it.
    private void CreateLayout()
    {
        DisposePipelines();
        ForgetSets();
        _layout?.Dispose();
        _layout = _device!.CreateResourceLayout(new ResourceLayoutDescription(
        [
            new ResourceLayoutEntry(0, ResourceKind.UniformBuffer, ShaderStages.Vertex),
            new ResourceLayoutEntry(0, ResourceKind.SampledTexture, ShaderStages.Fragment),
        ])
        { Name = "nobara.debug.ui" });
        _shaderVersion = _shader!.Version;
    }

    private void ForgetSets()
    {
        for (int slot = 0; slot < _sets.Length; slot++)
        {
            _sets[slot]?.Dispose();
            _sets[slot] = null;
        }

        foreach (ImageSets sets in _imageSets.Values)
        {
            sets.Dispose();
        }

        _imageSets.Clear();
    }

    private void DisposePipelines()
    {
        foreach ((_, _, GraphicsPipeline pipeline) in _pipelines)
        {
            pipeline.Dispose();
        }

        _pipelines.Clear();
    }

    // One pipeline per variant and set of target formats, created the first time the pass draws to them.
    private GraphicsPipeline PipelineFor(Framebuffer framebuffer, string variant)
    {
        IReadOnlyList<PixelFormat> colors = framebuffer.ColorFormats;
        foreach ((string Variant, PixelFormat[] Colors, GraphicsPipeline Pipeline) entry in _pipelines)
        {
            if (entry.Variant == variant && Same(entry.Colors, colors))
            {
                return entry.Pipeline;
            }
        }

        if (!_shader!.TryGetProgram(variant, out ShaderProgram? program))
        {
            throw new InvalidOperationException($"The shader '{ShaderId}' has no variant '{variant}'.");
        }

        PixelFormat[] formats = [.. colors];
        GraphicsPipeline pipeline = _device!.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "nobara.debug.ui",
            VertexShader = program.Vertex!,
            FragmentShader = program.Fragment,
            VertexBuffers =
            [
                new VertexBufferLayout(VertexSize,
                [
                    new VertexAttribute(0, VertexFormat.Float2, 0),
                    new VertexAttribute(1, VertexFormat.Float2, 8),
                    new VertexAttribute(2, VertexFormat.Byte4Norm, 16),
                ]),
            ],
            ResourceLayouts = [_layout!],
            Rasterizer = new RasterizerState { CullMode = CullMode.None, ScissorTest = true },
            Depth = DepthState.Disabled,
            Blend = BlendState.AlphaBlend,
            Outputs = new OutputDescription(formats, framebuffer.DepthFormat),
        });
        _pipelines.Add((variant, formats, pipeline));
        return pipeline;
    }

    private static bool Same(PixelFormat[] formats, IReadOnlyList<PixelFormat> colors)
    {
        if (formats.Length != colors.Count)
        {
            return false;
        }

        for (int i = 0; i < formats.Length; i++)
        {
            if (formats[i] != colors[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A command of a draw list: its clip rectangle, in logical units, its indices in the buffers of the frame, and its image, below 0 for the font atlas.</summary>
    private readonly record struct DrawCommand(Vector4 Clip, int Count, int FirstIndex, int BaseVertex, int Image);

    /// <summary>An image of the frame: its texture, and its layer and how its colors are kept, as the shader reads them.</summary>
    private readonly record struct DebugImage(Texture Texture, int Options);

    private sealed class ImageSets(ResourceSet?[] sets)
    {
        public ResourceSet?[] Sets { get; } = sets;

        public long LastFrame { get; set; }

        public void Dispose()
        {
            foreach (ResourceSet? set in Sets)
            {
                set?.Dispose();
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Size = UniformSize)]
    private readonly record struct FrameUniforms(Matrix4x4 Projection, int DecodeSrgb);
}
