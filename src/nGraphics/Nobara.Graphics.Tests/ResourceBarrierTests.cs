// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Graphics.Tests.Support;

namespace Nobara.Graphics.Tests;

/// <summary>A barrier moves one resource from a usage to another; the device can follow the usages and find a missing barrier.</summary>
public sealed class ResourceBarrierTests
{
    private readonly FakeDevice _device = new() { ValidatesUsage = true };
    private readonly CommandBuffer _commands;

    public ResourceBarrierTests() => _commands = _device.CreateCommandBuffer("main");

    [Fact]
    public void A_barrier_records_its_resource_and_both_usages()
    {
        GpuBuffer data = _device.CreateBuffer(new BufferDescription(256, BufferUsage.Storage | BufferUsage.Vertex) { Name = "data" });

        _commands.Begin();
        _commands.Barrier(data, ResourceUsage.StorageWrite, ResourceUsage.Vertex);
        _commands.End();

        Command barrier = Assert.Single(_commands.Commands.ToArray());
        Assert.Equal(CommandKind.ResourceBarrier, barrier.Kind);
        Assert.Same(data, _commands.GetObject<GpuBuffer>(barrier.Object));
        Assert.Equal(ResourceUsage.StorageWrite, (ResourceUsage)barrier.A);
        Assert.Equal(ResourceUsage.Vertex, (ResourceUsage)barrier.B);
    }

    [Fact]
    public void A_barrier_refuses_usages_its_resource_cannot_have()
    {
        GpuBuffer uniforms = _device.CreateBuffer(new BufferDescription(256, BufferUsage.Uniform));
        GpuBuffer storage = _device.CreateBuffer(new BufferDescription(256, BufferUsage.Storage));
        Texture sampled = _device.CreateTexture(TextureDescription.Texture2D(PixelFormat.Rgba8Unorm, 4, 4, TextureUsage.Sampled));
        Texture depth = _device.CreateTexture(TextureDescription.Texture2D(PixelFormat.Depth24Stencil8, 4, 4, TextureUsage.DepthStencil | TextureUsage.Sampled));

        _commands.Begin();
        Assert.Throws<ArgumentException>(() => _commands.Barrier(uniforms, ResourceUsage.Uniform, ResourceUsage.StorageRead));
        Assert.Throws<ArgumentException>(() => _commands.Barrier(uniforms, ResourceUsage.Uniform, ResourceUsage.Sampled));
        Assert.Throws<ArgumentException>(() => _commands.Barrier(uniforms, ResourceUsage.Uniform, ResourceUsage.Uniform));
        Assert.Throws<ArgumentException>(() => _commands.Barrier(uniforms, ResourceUsage.Uniform, ResourceUsage.Undefined));
        Assert.Throws<ArgumentException>(() => _commands.Barrier(sampled, ResourceUsage.Undefined, ResourceUsage.ColorTarget));
        Assert.Throws<ArgumentException>(() => _commands.Barrier(depth, ResourceUsage.Undefined, ResourceUsage.ColorTarget));
        _commands.Barrier(storage, ResourceUsage.StorageWrite, ResourceUsage.StorageWrite);
        _commands.Barrier(depth, ResourceUsage.DepthWrite, ResourceUsage.Sampled);
        _commands.BeginRenderPass(_device.Swapchain.Framebuffer, new RenderPassDescription());
        Assert.Throws<InvalidOperationException>(() => _commands.Barrier(uniforms, ResourceUsage.CopyDestination, ResourceUsage.Uniform));
        _commands.EndRenderPass();
        _commands.End();
    }

    [Fact]
    public void A_storage_write_read_as_vertices_needs_a_barrier()
    {
        (ComputePipeline compute, ResourceSet set, GpuBuffer data) = StorageWriter();
        GraphicsPipeline draw = Make.Pipeline(_device, Make.SwapchainOutputs);

        _device.BeginFrame();
        Record(withBarrier: false);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _device.Submit(_commands));
        Assert.Contains("'data'", error.Message);
        Assert.Contains("'opaque'", error.Message);
        Assert.Contains("Vertex", error.Message);
        Assert.Contains("StorageWrite", error.Message);

        Record(withBarrier: true);
        _device.Submit(_commands);
        _device.EndFrame();
        Assert.Equal(ResourceUsage.Vertex, data.TrackedUsage);

        void Record(bool withBarrier)
        {
            data.TrackedUsage = ResourceUsage.Undefined;
            _commands.Begin();
            _commands.PushDebugGroup("cull");
            _commands.SetPipeline(compute);
            _commands.SetResourceSet(0, set);
            _commands.Dispatch(1);
            _commands.PopDebugGroup();
            if (withBarrier)
            {
                _commands.Barrier(data, ResourceUsage.StorageWrite, ResourceUsage.Vertex);
            }

            _commands.PushDebugGroup("opaque");
            _commands.BeginRenderPass(_device.Swapchain.Framebuffer, new RenderPassDescription());
            _commands.SetPipeline(draw);
            _commands.SetVertexBuffer(0, data);
            _commands.Draw(3);
            _commands.EndRenderPass();
            _commands.PopDebugGroup();
            _commands.End();
        }
    }

    [Fact]
    public void A_buffer_needs_no_barrier_before_its_first_use()
    {
        (ComputePipeline compute, ResourceSet set, GpuBuffer data) = StorageWriter();
        _device.UpdateBuffer(data, 0, [1, 2, 3, 4]);

        _device.BeginFrame();
        _commands.Begin();
        _commands.SetPipeline(compute);
        _commands.SetResourceSet(0, set);
        _commands.Dispatch(1);
        _commands.Barrier(data, ResourceUsage.StorageWrite, ResourceUsage.CopySource);
        _commands.End();
        _device.Submit(_commands);
        _device.EndFrame();

        Assert.Equal(ResourceUsage.CopySource, data.TrackedUsage);
    }

    [Fact]
    public void A_copy_inside_one_buffer_needs_it_as_destination()
    {
        GpuBuffer data = _device.CreateBuffer(new BufferDescription(256, BufferUsage.Vertex) { Name = "data" });

        _device.BeginFrame();
        _commands.Begin();
        _commands.UpdateBuffer(data, 0, [1, 2, 3, 4]);
        _commands.CopyBuffer(data, 0, data, 128, 4);
        _commands.Barrier(data, ResourceUsage.CopyDestination, ResourceUsage.Vertex);
        _commands.End();
        _device.Submit(_commands);
        _device.EndFrame();

        Assert.Equal(ResourceUsage.Vertex, data.TrackedUsage);
    }

    [Fact]
    public void A_render_target_moves_to_color_then_to_sampled()
    {
        Texture color = _device.CreateTexture(TextureDescription.Texture2D(PixelFormat.Rgba8Unorm, 64, 64, TextureUsage.RenderTarget | TextureUsage.Sampled) with { Name = "scene" });
        Framebuffer framebuffer = _device.CreateFramebuffer(new FramebufferDescription([new(color)]));
        GraphicsPipeline draw = Make.Pipeline(_device, new OutputDescription([PixelFormat.Rgba8Unorm], PixelFormat.None));
        ResourceLayout layout = _device.CreateResourceLayout(new ResourceLayoutDescription([new(0, ResourceKind.SampledTexture, ShaderStages.Fragment)]));
        GraphicsPipeline tonemap = Make.Pipeline(_device, Make.SwapchainOutputs, layout);
        ResourceSet set = _device.CreateResourceSet(new ResourceSetDescription(layout, [BoundResource.Of(color, _device.CreateSampler(new SamplerDescription()))]));

        _device.BeginFrame();
        Record(ResourceUsage.Undefined, null);
        Assert.Contains("ColorTarget", Assert.Throws<InvalidOperationException>(() => _device.Submit(_commands)).Message);

        color.TrackedUsage = ResourceUsage.Undefined;
        Record(ResourceUsage.ColorTarget, null);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _device.Submit(_commands));
        Assert.Contains("'scene'", error.Message);
        Assert.Contains("'tonemap'", error.Message);

        color.TrackedUsage = ResourceUsage.Undefined;
        Record(ResourceUsage.ColorTarget, ResourceUsage.Sampled);
        _device.Submit(_commands);
        _device.EndFrame();

        void Record(ResourceUsage first, ResourceUsage? second)
        {
            _commands.Begin();
            if (first != ResourceUsage.Undefined)
            {
                _commands.Barrier(color, ResourceUsage.Undefined, first);
            }

            _commands.PushDebugGroup("scene");
            _commands.BeginRenderPass(framebuffer, new RenderPassDescription());
            _commands.SetPipeline(draw);
            _commands.Draw(3);
            _commands.EndRenderPass();
            _commands.PopDebugGroup();
            if (second is { } after)
            {
                _commands.Barrier(color, ResourceUsage.ColorTarget, after);
            }

            _commands.PushDebugGroup("tonemap");
            _commands.BeginRenderPass(_device.Swapchain.Framebuffer, new RenderPassDescription());
            _commands.SetPipeline(tonemap);
            _commands.SetResourceSet(0, set);
            _commands.Draw(3);
            _commands.EndRenderPass();
            _commands.PopDebugGroup();
            _commands.End();
        }
    }

    [Fact]
    public void A_barrier_starts_from_the_usage_the_resource_is_in()
    {
        Texture texture = _device.CreateTexture(TextureDescription.Texture2D(PixelFormat.Rgba8Unorm, 4, 4, TextureUsage.Sampled | TextureUsage.Storage) with { Name = "image" });
        _device.UpdateTexture(texture, new TextureRegion(0, 0, 0, 0, 4, 4, 1), new byte[64]);
        Assert.Equal(ResourceUsage.Sampled, texture.TrackedUsage);

        _device.BeginFrame();
        _commands.Begin();
        _commands.Barrier(texture, ResourceUsage.StorageRead, ResourceUsage.StorageWrite);
        _commands.End();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _device.Submit(_commands));
        Assert.Contains("'image'", error.Message);
        Assert.Contains("Sampled", error.Message);

        _commands.Begin();
        _commands.Barrier(texture, ResourceUsage.Undefined, ResourceUsage.StorageWrite);
        _commands.End();
        _device.Submit(_commands);
        _device.EndFrame();
        Assert.Equal(ResourceUsage.StorageWrite, texture.TrackedUsage);
    }

    [Fact]
    public void A_pipeline_that_writes_depth_needs_a_depth_in_DepthWrite()
    {
        Texture depth = _device.CreateTexture(TextureDescription.Texture2D(PixelFormat.Depth24Stencil8, 64, 64, TextureUsage.DepthStencil) with { Name = "depth" });
        Framebuffer framebuffer = _device.CreateFramebuffer(new FramebufferDescription([], new FramebufferAttachment(depth)));
        GraphicsPipeline writes = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            VertexShader = Make.Shader(_device, ShaderStages.Vertex),
            Outputs = new OutputDescription([], PixelFormat.Depth24Stencil8),
            Depth = DepthState.LessEqual,
            Name = "prepass",
        });

        _device.BeginFrame();
        _commands.Begin();
        _commands.Barrier(depth, ResourceUsage.Undefined, ResourceUsage.DepthRead);
        _commands.BeginRenderPass(framebuffer, new RenderPassDescription());
        _commands.SetPipeline(writes);
        _commands.Draw(3);
        _commands.EndRenderPass();
        _commands.End();
        Assert.Contains("DepthWrite", Assert.Throws<InvalidOperationException>(() => _device.Submit(_commands)).Message);
        _device.EndFrame();
    }

    [Fact]
    public void Without_validation_the_device_follows_nothing()
    {
        _device.ValidatesUsage = false;
        Texture color = _device.CreateTexture(TextureDescription.Texture2D(PixelFormat.Rgba8Unorm, 64, 64, TextureUsage.RenderTarget));
        Framebuffer framebuffer = _device.CreateFramebuffer(new FramebufferDescription([new(color)]));

        _device.BeginFrame();
        _commands.Begin();
        _commands.BeginRenderPass(framebuffer, new RenderPassDescription());
        _commands.EndRenderPass();
        _commands.End();
        _device.Submit(_commands);
        _device.EndFrame();

        Assert.Equal(ResourceUsage.Undefined, color.TrackedUsage);
    }

    private (ComputePipeline Pipeline, ResourceSet Set, GpuBuffer Data) StorageWriter()
    {
        ResourceLayout layout = _device.CreateResourceLayout(new ResourceLayoutDescription([new(0, ResourceKind.ReadWriteStorageBuffer, ShaderStages.Compute)]));
        ComputePipeline pipeline = _device.CreateComputePipeline(new ComputePipelineDescription(Make.Shader(_device, ShaderStages.Compute), [layout]));
        GpuBuffer data = _device.CreateBuffer(new BufferDescription(256, BufferUsage.Storage | BufferUsage.Vertex) { Name = "data" });
        ResourceSet set = _device.CreateResourceSet(new ResourceSetDescription(layout, [BoundResource.Of(data)]));
        return (pipeline, set, data);
    }
}
