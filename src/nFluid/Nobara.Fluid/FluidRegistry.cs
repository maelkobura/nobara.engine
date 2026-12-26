// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using System.Text;
using Nobara.Core;
using Nobara.Core.Logging;
using Nobara.Core.Resources;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>A <c>Fluid</c> resource, decoded once per process.</summary>
internal sealed record FluidDefinition(ResourceData Resource, Schemas.Fluid Content)
{
    public static FluidDefinition Decode(ResourceData resource) => new(resource, Schemas.Fluid.Parser.ParseFrom(resource.Content.Span));
}

/// <summary>The fluids of a context, and the names that a chunk is written with for their indices.</summary>
internal sealed class FluidRegistry(Logger logger) : IFluidRegistry, IChannelIdentities
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Fluid> _byId = new(StringComparer.Ordinal);
    private Fluid[]? _known;

    // By index less one, unknown fluids at the end; replaced as a whole, so that a reader needs no lock.
    private Entry[] _all = [];

    public IReadOnlyList<Fluid> Fluids => Known;

    /// <summary>Gets the number of indices given, those of the fluids that no module defines included.</summary>
    internal int Count { [HotPath] get => Volatile.Read(ref _all).Length; }

    int IChannelIdentities.Bits { [HotPath] get => FluidCell.TypeBits; }

    private Fluid[] Known => _known ?? throw new InvalidOperationException("The fluid registry is built while nFluid initializes; a module that depends on nobara.fluid reads it from its own initialization on.");

    public Fluid Get(string objectId) =>
        TryGet(objectId, out Fluid? fluid) ? fluid : throw new KeyNotFoundException($"No fluid has the identifier '{objectId}'.");

    public bool TryGet(string objectId, [NotNullWhen(true)] out Fluid? fluid)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        _ = Known;
        lock (_lock)
        {
            if (_byId.TryGetValue(objectId, out fluid) && !fluid.IsUnknown)
            {
                return true;
            }
        }

        fluid = null;
        return false;
    }

    [HotPath]
    public Fluid? Get(FluidCell cell)
    {
        if (cell.IsEmpty)
        {
            return null;
        }

        Entry[] all = Volatile.Read(ref _all);
        return cell.FluidIndex <= all.Length ? all[cell.FluidIndex - 1].Fluid : throw new ArgumentOutOfRangeException(nameof(cell), "No fluid of this context has the index of the cell.");
    }

    [HotPath]
    ReadOnlySpan<byte> IChannelIdentities.GetName(uint identity) => Volatile.Read(ref _all)[identity - 1].Name;

    // A chunk names what it holds. A fluid that no module defines gets an index too, on a client as well: a chunk that a client refused would be asked again without end.
    bool IChannelIdentities.TryGetIdentity(string name, out uint identity)
    {
        lock (_lock)
        {
            if (_byId.TryGetValue(name, out Fluid? fluid))
            {
                identity = (uint)fluid.Index;
                return true;
            }

            identity = 0;
            if (_all.Length >= IFluidRegistry.MaxFluids || !name.StartsWith(FluidModule.FluidType + ":", StringComparison.Ordinal))
            {
                return false;
            }

            var unknown = new Fluid(_all.Length + 1, name);
            _byId.Add(name, unknown);
            Volatile.Write(ref _all, [.. _all, new Entry(unknown)]);
            identity = (uint)unknown.Index;
        }

        logger.Warning($"A chunk holds the fluid '{name}', which no module defines: its cells are kept as they are.");
        return true;
    }

    /// <summary>Builds the registry.</summary>
    /// <exception cref="FluidLoadException">A fluid cannot be loaded, or there are too many.</exception>
    public void Build(IReadOnlyList<FluidDefinition> definitions)
    {
        var problems = new List<FluidProblem>();
        FluidDefinition[] sorted = [.. definitions.OrderBy(d => d.Resource.ObjectId, StringComparer.Ordinal)];
        var fluids = new Fluid[sorted.Length];
        for (int i = 0; i < sorted.Length; i++)
        {
            (ResourceData resource, Schemas.Fluid content) = sorted[i];
            var broken = new List<FluidRuleProblem>();
            FluidRules.Check(content, broken);
            problems.AddRange(broken.Select(p => new FluidProblem(resource.ObjectId, $"{p.Path}: {p.Message}", resource.Source)));
            if (i == IFluidRegistry.MaxFluids)
            {
                problems.Add(new FluidProblem(resource.ObjectId, $"the modules define {sorted.Length} fluids, and a context holds {IFluidRegistry.MaxFluids} at most", resource.Source));
            }

            fluids[i] = new Fluid(i + 1, resource, content);
        }

        if (problems.Count > 0)
        {
            throw new FluidLoadException(problems);
        }

        foreach (Fluid fluid in fluids)
        {
            _byId.Add(fluid.ObjectId, fluid);
        }

        _all = [.. fluids.Select(f => new Entry(f))];
        _known = fluids;
    }

    private readonly struct Entry(Fluid fluid)
    {
        public readonly Fluid Fluid = fluid;
        public readonly byte[] Name = Encoding.UTF8.GetBytes(fluid.ObjectId);
    }
}
