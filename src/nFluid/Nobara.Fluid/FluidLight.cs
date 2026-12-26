// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Resources;
using Nobara.Lighting;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>
/// Gives the light that the fluids emit and filter to nLighting, on the server
/// and on its clients. Created only when nLighting is active and a fluid does
/// something to light.
/// </summary>
/// <remarks>The kind of a cell, for nLighting, is the index of its fluid.</remarks>
[UsesOptionalDependency(ModuleId)]
internal sealed class FluidLight : IDisposable
{
    /// <summary>The identifier of nLighting.</summary>
    public const string ModuleId = "nobara.lighting";

    /// <summary>
    /// The amount from which a cell emits and filters: the least that a volume
    /// at rest leaves in a cell. All of the effect or none, so that a flow
    /// whose amounts vary does not start the light again.
    /// </summary>
    public const int Threshold = VolumeRule.Thin;

    private readonly LightLayer _light;
    private readonly IDisposable _changes;

    private FluidLight(ModuleContext context, FluidLayer layer, LightEffect[] effects)
    {
        _light = context.Resolve<ILighting>().AddLayer(context, new Source(layer.Channel, effects), effects);
        _changes = layer.Subscribe(context, OnChanged);
    }

    /// <summary>Adds the fluids of a context to its light.</summary>
    /// <returns><see langword="null"/> when no fluid does anything to light.</returns>
    /// <exception cref="FluidLoadException">A light property cannot be read.</exception>
    public static FluidLight? Create(ModuleContext context, FluidLayer layer, FluidRegistry fluids)
    {
        ILightSources sources = context.Resolve<ILightSources>();
        var effects = new LightEffect[fluids.Fluids.Count + 1];
        var problems = new List<FluidProblem>();
        foreach (Fluid fluid in fluids.Fluids)
        {
            ResourceData resource = fluid.Resource!;
            if (sources.TryReadEffect(resource, out LightEffect effect, out string? problem)) effects[fluid.Index] = effect;
            else problems.Add(new FluidProblem(resource.ObjectId, problem, resource.Source));
        }

        if (problems.Count > 0) throw new FluidLoadException(problems);
        return Array.TrueForAll(effects, e => e.IsNone) ? null : new FluidLight(context, layer, effects);
    }

    /// <summary>Takes the fluids away from the light.</summary>
    public void Dispose()
    {
        _changes.Dispose();
        _light.Dispose();
    }

    private void OnChanged(in FluidChanges changes) => _light.Update(changes.Grid, changes.Chunk, changes.Words);

    private sealed class Source : ILightLayerSource
    {
        private readonly DenseChannelDefinition _channel;
        private readonly bool[] _acts = new bool[1 << FluidCell.TypeBits];
        private readonly ushort[] _values = new ushort[Chunk.Volume];

        // A fluid that no module defines gets its index later, and has no effect.
        public Source(DenseChannelDefinition channel, LightEffect[] effects)
        {
            _channel = channel;
            for (int i = 0; i < effects.Length; i++) _acts[i] = !effects[i].IsNone;
        }

        [HotPath]
        public byte GetKind(Chunk chunk, int localIndex) => ToKind(chunk.GetChannel(_channel, localIndex));

        [HotPath]
        public bool CopyKinds(Chunk chunk, Span<byte> kinds)
        {
            if (!chunk.CopyChannel(_channel, _values)) return false;

            // Cells side by side often hold the same.
            ushort last = 0;
            byte kind = 0;
            for (int i = 0; i < kinds.Length; i++)
            {
                ushort value = _values[i];
                if (value != last) (last, kind) = (value, ToKind(value));
                kinds[i] = kind;
            }

            return true;
        }

        [HotPath]
        private byte ToKind(uint value)
        {
            FluidCell cell = FluidCell.FromRaw(value);
            return cell.Amount >= Threshold && _acts[cell.FluidIndex] ? (byte)cell.FluidIndex : (byte)0;
        }
    }
}
