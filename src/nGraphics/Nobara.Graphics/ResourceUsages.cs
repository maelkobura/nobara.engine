// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Graphics;

/// <summary>Which <see cref="ResourceUsage"/> values a buffer or a texture can have.</summary>
public static class ResourceUsages
{
    /// <summary>Tells whether a buffer can have a usage: the usage needs the matching <see cref="BufferUsage"/>.</summary>
    /// <param name="buffer">The buffer.</param>
    /// <param name="usage">The usage.</param>
    /// <returns><see langword="true"/> when the buffer can have it.</returns>
    [HotPath]
    public static bool IsValidFor(GpuBuffer buffer, ResourceUsage usage)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return usage switch
        {
            ResourceUsage.Undefined or ResourceUsage.CopySource or ResourceUsage.CopyDestination => true,
            ResourceUsage.StorageRead or ResourceUsage.StorageWrite => (buffer.Usage & BufferUsage.Storage) != 0,
            ResourceUsage.Vertex => (buffer.Usage & BufferUsage.Vertex) != 0,
            ResourceUsage.Index => (buffer.Usage & BufferUsage.Index) != 0,
            ResourceUsage.Uniform => (buffer.Usage & BufferUsage.Uniform) != 0,
            ResourceUsage.Indirect => (buffer.Usage & BufferUsage.Indirect) != 0,
            _ => false,
        };
    }

    /// <summary>Tells whether a texture can have a usage: the usage needs the matching <see cref="TextureUsage"/> and format.</summary>
    /// <param name="texture">The texture.</param>
    /// <param name="usage">The usage.</param>
    /// <returns><see langword="true"/> when the texture can have it.</returns>
    [HotPath]
    public static bool IsValidFor(Texture texture, ResourceUsage usage)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return usage switch
        {
            ResourceUsage.Undefined or ResourceUsage.CopySource or ResourceUsage.CopyDestination => true,
            ResourceUsage.ColorTarget => (texture.Usage & TextureUsage.RenderTarget) != 0 && !PixelFormats.IsDepth(texture.Format),
            ResourceUsage.DepthWrite or ResourceUsage.DepthRead => (texture.Usage & TextureUsage.DepthStencil) != 0 && PixelFormats.IsDepth(texture.Format),
            ResourceUsage.Sampled => (texture.Usage & TextureUsage.Sampled) != 0,
            ResourceUsage.StorageRead or ResourceUsage.StorageWrite => (texture.Usage & TextureUsage.Storage) != 0,
            _ => false,
        };
    }
}

/// <summary>
/// Follows the usage of each buffer and texture through submitted commands,
/// and throws when a command finds a resource in another usage than its own:
/// a barrier is missing or wrong.
/// </summary>
internal sealed class UsageValidator
{
    private readonly ResourceSet?[] _sets = new ResourceSet?[CommandBuffer.MaxResourceSets];
    private string?[] _groups = new string?[8];
    private int _groupDepth;
    private Framebuffer? _pass;

    /// <summary>Checks commands before they run, and moves the usages they set.</summary>
    /// <param name="commands">The commands.</param>
    /// <exception cref="InvalidOperationException">A command finds a resource in the wrong usage.</exception>
    [HotPath]
    public void Validate(CommandBuffer commands)
    {
        _groupDepth = 0;
        _pass = null;
        Array.Clear(_sets);
        foreach (Command c in commands.Commands)
        {
            switch (c.Kind)
            {
                case CommandKind.PushDebugGroup:
                    if (_groupDepth == _groups.Length)
                    {
                        Array.Resize(ref _groups, _groups.Length * 2);
                    }

                    _groups[_groupDepth++] = commands.GetObject<string>(c.Object);
                    break;
                case CommandKind.PopDebugGroup:
                    _groups[--_groupDepth] = null;
                    break;
                case CommandKind.ResourceBarrier:
                    Barrier(commands.GetObject<GraphicsResource>(c.Object), (ResourceUsage)c.A, (ResourceUsage)c.B);
                    break;
                case CommandKind.BeginRenderPass:
                    BeginPass(commands.GetObject<Framebuffer>(c.Object));
                    break;
                case CommandKind.EndRenderPass:
                    _pass = null;
                    Array.Clear(_sets);
                    break;
                case CommandKind.SetGraphicsPipeline:
                    CheckDepthWrite(commands.GetObject<GraphicsPipeline>(c.Object));
                    Array.Clear(_sets);
                    break;
                case CommandKind.SetComputePipeline:
                    Array.Clear(_sets);
                    break;
                case CommandKind.SetResourceSet:
                    _sets[c.A] = commands.GetObject<ResourceSet>(c.Object);
                    break;
                case CommandKind.SetVertexBuffer:
                    Use(commands.GetObject<GpuBuffer>(c.Object), ResourceUsage.Vertex, ResourceUsage.Vertex, "a vertex binding");
                    break;
                case CommandKind.SetIndexBuffer:
                    Use(commands.GetObject<GpuBuffer>(c.Object), ResourceUsage.Index, ResourceUsage.Index, "the index binding");
                    break;
                case CommandKind.Draw or CommandKind.DrawIndexed or CommandKind.Dispatch:
                    UseSets();
                    break;
                case CommandKind.DrawIndirect or CommandKind.DrawIndexedIndirect or CommandKind.DispatchIndirect:
                    UseSets();
                    Use(commands.GetObject<GpuBuffer>(c.Object), ResourceUsage.Indirect, ResourceUsage.Indirect, "indirect arguments");
                    break;
                case CommandKind.DrawIndexedIndirectCount:
                    UseSets();
                    Use(commands.GetObject<GpuBuffer>(c.Object), ResourceUsage.Indirect, ResourceUsage.Indirect, "indirect arguments");
                    Use(commands.GetObject<GpuBuffer>(c.Object2), ResourceUsage.Indirect, ResourceUsage.Indirect, "an indirect count");
                    break;
                case CommandKind.UpdateBuffer:
                    Use(commands.GetObject<GpuBuffer>(c.Object), ResourceUsage.CopyDestination, ResourceUsage.CopyDestination, "an update");
                    break;
                case CommandKind.CopyBuffer:
                    // A copy inside one buffer writes it: it is the destination.
                    if (!ReferenceEquals(commands.GetObject<GpuBuffer>(c.Object), commands.GetObject<GpuBuffer>(c.Object2)))
                    {
                        Use(commands.GetObject<GpuBuffer>(c.Object), ResourceUsage.CopySource, ResourceUsage.CopySource, "a copy");
                    }

                    Use(commands.GetObject<GpuBuffer>(c.Object2), ResourceUsage.CopyDestination, ResourceUsage.CopyDestination, "a copy");
                    break;
                case CommandKind.GenerateMipmaps:
                    Use(commands.GetObject<Texture>(c.Object), ResourceUsage.CopyDestination, ResourceUsage.CopyDestination, "a mipmap generation");
                    break;
            }
        }
    }

    [HotPath]
    private static ResourceUsage UsageOf(GraphicsResource resource) => resource switch
    {
        GpuBuffer buffer => buffer.TrackedUsage,
        Texture texture => texture.TrackedUsage,
        _ => ResourceUsage.Undefined,
    };

    [HotPath]
    private static void SetUsage(GraphicsResource resource, ResourceUsage usage)
    {
        if (resource is GpuBuffer buffer)
        {
            buffer.TrackedUsage = usage;
        }
        else if (resource is Texture texture)
        {
            texture.TrackedUsage = usage;
        }
    }

    [HotPath]
    private void Barrier(GraphicsResource resource, ResourceUsage before, ResourceUsage after)
    {
        ResourceUsage current = UsageOf(resource);
        if (before != ResourceUsage.Undefined && current != before && !(current == ResourceUsage.Undefined && resource is GpuBuffer))
        {
            throw new InvalidOperationException($"A barrier in pass '{Where()}' moves {resource} from {before}, but it is in {current}: start the barrier from {current}.");
        }

        SetUsage(resource, after);
    }

    [HotPath]
    private void BeginPass(Framebuffer framebuffer)
    {
        _pass = framebuffer;
        Array.Clear(_sets);
        if (framebuffer.IsSwapchain)
        {
            return;
        }

        foreach (Texture color in framebuffer.ColorTextures)
        {
            Use(color, ResourceUsage.ColorTarget, ResourceUsage.ColorTarget, "a color attachment");
        }

        if (framebuffer.DepthTexture is { } depth)
        {
            Use(depth, ResourceUsage.DepthWrite, ResourceUsage.DepthRead, "the depth attachment");
        }
    }

    [HotPath]
    private void CheckDepthWrite(GraphicsPipeline pipeline)
    {
        if (pipeline.Description.Depth.WriteEnabled && _pass?.DepthTexture is { } depth && depth.TrackedUsage == ResourceUsage.DepthRead)
        {
            throw new InvalidOperationException($"{pipeline} writes depth in pass '{Where()}', but {depth} is in DepthRead: move it to DepthWrite before the render pass.");
        }
    }

    [HotPath]
    private void UseSets()
    {
        foreach (ResourceSet? set in _sets)
        {
            if (set is null)
            {
                continue;
            }

            ReadOnlySpan<BoundResource> resources = set.ResourceArray;
            for (int i = 0; i < resources.Length; i++)
            {
                BoundResource bound = resources[i];
                switch (set.Layout.EntryArray[i].Kind)
                {
                    case ResourceKind.UniformBuffer:
                        Use(bound.Buffer!, ResourceUsage.Uniform, ResourceUsage.Uniform, "a uniform binding");
                        break;
                    case ResourceKind.ReadOnlyStorageBuffer:
                        Use(bound.Buffer!, ResourceUsage.StorageRead, ResourceUsage.StorageRead, "a read-only storage binding");
                        break;
                    case ResourceKind.ReadWriteStorageBuffer:
                        Use(bound.Buffer!, ResourceUsage.StorageWrite, ResourceUsage.StorageWrite, "a read-write storage binding");
                        break;
                    case ResourceKind.SampledTexture:
                        Use(bound.Texture!, ResourceUsage.Sampled, ResourceUsage.DepthRead, "a sampled binding");
                        break;
                    case ResourceKind.StorageTexture:
                        Use(bound.Texture!, ResourceUsage.StorageWrite, ResourceUsage.StorageRead, "a storage image binding");
                        break;
                }
            }
        }
    }

    // A buffer that no command used yet needs no barrier: what the CPU wrote is visible to every command.
    [HotPath]
    private void Use(GraphicsResource resource, ResourceUsage usage, ResourceUsage alternative, string what)
    {
        ResourceUsage current = UsageOf(resource);
        if (current == usage || current == alternative)
        {
            return;
        }

        if (current == ResourceUsage.Undefined && resource is GpuBuffer)
        {
            SetUsage(resource, usage);
            return;
        }

        throw new InvalidOperationException($"{resource} is used as {usage} by {what} in pass '{Where()}', but it is in {current}: add a barrier from {current} to {usage} before.");
    }

    [HotPath]
    private string Where() => _groupDepth == 0 ? "(none)" : _groups[_groupDepth - 1]!;
}
