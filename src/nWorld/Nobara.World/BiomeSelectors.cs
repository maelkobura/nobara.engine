// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Runtime.Intrinsics;
using Nobara.Core;

namespace Nobara.World;

/// <summary>
/// Chooses the biome of a position from its values on the axes that the
/// generator declares. A module registers its own with
/// <see cref="IGeneratorRegistry.RegisterSelector"/>.
/// </summary>
/// <remarks>
/// The choice depends on the values only, and several threads ask for it at
/// once: a selector prepares what it needs when it is created, and changes
/// nothing afterward.
/// </remarks>
[DeterministicGeneration]
public interface IBiomeSelector
{
    /// <summary>Chooses a biome.</summary>
    /// <param name="axes">The value on each axis, in the order of <see cref="BiomeSelectorSettings.Axes"/>.</param>
    /// <returns>The index of the biome in <see cref="Generator.Biomes"/>.</returns>
    [HotPath]
    int Select(ReadOnlySpan<double> axes);
}

/// <summary>A selector that a module registers. Dispose it to withdraw it: the generators that use it are then no longer available.</summary>
public sealed class BiomeSelectorRegistration : IDisposable
{
    private bool _revoked;

    internal BiomeSelectorRegistration(ModuleContext module, string name, Func<Generator, IBiomeSelector?> create) =>
        (Module, Name, Create) = (module, name, create);

    /// <summary>Gets the name of the selector, which the <c>type</c> of a <c>&lt;Selector&gt;</c> gives.</summary>
    public string Name { get; }

    /// <summary>Gets whether the selector can be used.</summary>
    public bool IsActive => !_revoked && Module.IsModuleActive(Module.Module.Id);

    internal ModuleContext Module { get; }

    internal Func<Generator, IBiomeSelector?> Create { get; }

    /// <summary>Withdraws the selector. A second call does nothing.</summary>
    public void Dispose() => _revoked = true;
}

/// <summary>
/// The default selector: the biome whose target is the nearest wins. Along
/// each axis, the distance is 0 inside the range of the target, and otherwise
/// the distance to its nearest bound, multiplied by the weight of the axis.
/// </summary>
internal sealed class NearestSelector : IBiomeSelector
{
    // The width of a vector of doubles, whatever the processor: only its speed changes.
    private const int GroupSize = 4;

    private readonly double[] _weights;
    private readonly int[] _biomes;

    // The biomes, by groups; for each group, on each axis, the lowest value of each biome, then the highest.
    private readonly double[] _bounds;

    private NearestSelector(ImmutableArray<BiomeAxis> axes, int[] biomes, double[] bounds)
    {
        _weights = [.. axes.Select(a => a.Weight)];
        _biomes = biomes;
        _bounds = bounds;
    }

    /// <summary>Creates the selector of a generator; a biome without a target is never chosen.</summary>
    /// <returns>The selector, or <see langword="null"/> when no biome has a target.</returns>
    public static NearestSelector? Create(Generator generator)
    {
        ImmutableArray<BiomeAxis> axes = generator.Selector!.Axes;
        int[] biomes = [.. Enumerable.Range(0, generator.Biomes.Length).Where(i => generator.Biomes[i].Parameters.Target != BiomeTarget.Empty)];
        if (biomes.Length == 0) return null;
        int groups = (biomes.Length + GroupSize - 1) / GroupSize;
        double[] bounds = new double[groups * axes.Length * 2 * GroupSize];
        for (int i = 0; i < groups * GroupSize; i++)
        {
            for (int axis = 0; axis < axes.Length; axis++)
            {
                // The places left in the last group are infinitely far.
                (double min, double max) = i >= biomes.Length ? (double.PositiveInfinity, double.NegativeInfinity)
                    : generator.Biomes[biomes[i]].Parameters.Target.TryGet(axes[axis].Name, out AxisRange range) ? (range.Min, range.Max)
                    : (double.NegativeInfinity, double.PositiveInfinity);
                int at = (((i / GroupSize * axes.Length) + axis) * 2 * GroupSize) + (i % GroupSize);
                bounds[at] = min;
                bounds[at + GroupSize] = max;
            }
        }

        return new NearestSelector(axes, biomes, bounds);
    }

    [HotPath]
    public int Select(ReadOnlySpan<double> axes)
    {
        int nearest = 0;
        double shortest = double.PositiveInfinity;
        ReadOnlySpan<double> bounds = _bounds;
        for (int first = 0; first < _biomes.Length; first += GroupSize)
        {
            Vector256<double> sums = Vector256<double>.Zero;
            for (int axis = 0; axis < _weights.Length; axis++)
            {
                Vector256<double> value = Vector256.Create(axes[axis]);
                Vector256<double> under = Vector256.Create(bounds[..GroupSize]) - value;
                Vector256<double> over = value - Vector256.Create(bounds.Slice(GroupSize, GroupSize));
                Vector256<double> distance = Vector256.Max(Vector256.Max(under, over), Vector256<double>.Zero) * _weights[axis];
                sums += distance * distance;
                bounds = bounds[(2 * GroupSize)..];
            }

            if (!Vector256.LessThanAny(sums, Vector256.Create(shortest))) continue;
            for (int i = 0; i < GroupSize; i++)
            {
                // At the same distance, the first one stays: the biomes are sorted by identifier.
                if (sums[i] >= shortest) continue;
                shortest = sums[i];
                nearest = first + i;
            }

            if (shortest == 0) break;
        }

        return _biomes[nearest];
    }
}

/// <summary>A simple selector: a single axis cut into slices, each biome giving the lowest value of its own.</summary>
internal sealed class ThresholdSelector : IBiomeSelector
{
    private readonly double[] _thresholds;
    private readonly int[] _biomes;

    private ThresholdSelector(double[] thresholds, int[] biomes) => (_thresholds, _biomes) = (thresholds, biomes);

    /// <summary>Creates the selector of a generator; a biome without a target is never chosen.</summary>
    /// <returns>The selector, or <see langword="null"/> when no biome has a target.</returns>
    /// <exception cref="ArgumentException">The selector has several axes, or a target is not the start of a slice.</exception>
    public static ThresholdSelector? Create(Generator generator)
    {
        if (generator.Selector!.Axes.Length != 1) throw new ArgumentException($"the selector '{BiomeSelectorSettings.ThresholdsType}' takes a single axis, and '{generator}' declares {generator.Selector.Axes.Length}");
        var slices = new List<(double Min, int Biome)>();
        for (int i = 0; i < generator.Biomes.Length; i++)
        {
            IBiomeParameters parameters = generator.Biomes[i].Parameters;
            if (parameters.Target == BiomeTarget.Empty) continue;
            AxisRange range = parameters.Target.Axes[0];
            if (double.IsInfinity(range.Min) || !double.IsPositiveInfinity(range.Max))
            {
                throw new ArgumentException($"the target of '{parameters.ObjectId}' must give only 'min', the lowest value of its slice: the selector '{BiomeSelectorSettings.ThresholdsType}' ends the slice where the next one starts");
            }

            // Of two biomes with the same threshold, the first one stays: a warning told it.
            if (!slices.Exists(s => s.Min == range.Min)) slices.Add((range.Min, i));
        }

        if (slices.Count == 0) return null;
        (double Min, int Biome)[] sorted = [.. slices.OrderBy(s => s.Min)];
        return new ThresholdSelector([.. sorted.Select(s => s.Min)], [.. sorted.Select(s => s.Biome)]);
    }

    [HotPath]
    public int Select(ReadOnlySpan<double> axes)
    {
        // The last slice that starts at the value or under it; under every threshold, the first slice.
        double value = axes[0];
        int low = 0;
        int high = _thresholds.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (_thresholds[middle] <= value) low = middle;
            else high = middle - 1;
        }

        return _biomes[low];
    }
}
