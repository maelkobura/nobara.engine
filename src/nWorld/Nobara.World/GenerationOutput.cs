// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.World;

/// <summary>Puts what the stages made of a kind of value in the chunk that enters the world.</summary>
/// <typeparam name="T">The type of a value.</typeparam>
/// <param name="values">The values of the finished chunk, as the last stage that writes them left them.</param>
/// <param name="content">The content of the chunk, whose blocks are finished: change neither these nor the heights.</param>
/// <remarks>It runs in the job that loads the chunk, on several threads at once.</remarks>
public delegate void GenerationOutputHandler<T>(ReadOnlySpan<T> values, ChunkContent content)
    where T : unmanaged;

/// <summary>What brings a kind of value into the world with the blocks (<see cref="IGeneratorRegistry.RegisterOutput"/>).</summary>
/// <remarks>The registration of a module that its error policy turned off is not active either.</remarks>
public abstract class GenerationOutput : IDisposable
{
    private volatile bool _revoked;

    private protected GenerationOutput(ModuleContext module, GenerationData data) => (Module, Data) = (module, data);

    /// <summary>Gets the kind of value.</summary>
    public GenerationData Data { get; }

    /// <summary>Gets whether the values enter the world.</summary>
    public bool IsActive => !_revoked && Module.IsModuleActive(Module.Module.Id);

    internal ModuleContext Module { get; }

    /// <summary>Withdraws the handler: the next chunks come without these values. A second call does nothing.</summary>
    public void Dispose() => _revoked = true;

    [HotPath]
    internal abstract void Write(Array values, ChunkContent content);
}

/// <summary>The output of values of one type.</summary>
internal sealed class GenerationOutput<T>(ModuleContext module, GenerationData<T> data, GenerationOutputHandler<T> handler) : GenerationOutput(module, data)
    where T : unmanaged
{
    [HotPath]
    internal override void Write(Array values, ChunkContent content) => handler((T[])values, content);
}
