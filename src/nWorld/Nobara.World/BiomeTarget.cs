// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Nobara.Core.Resources;

namespace Nobara.World;

/// <summary>The values of an axis that a biome aims at: a point, or a range.</summary>
/// <param name="Axis">The name of the axis: <c>temperature</c>.</param>
/// <param name="Min">The lowest value, negative infinity when the range has no lower bound.</param>
/// <param name="Max">The highest value, positive infinity when the range has no upper bound.</param>
public readonly record struct AxisRange(string Axis, double Min, double Max)
{
    /// <summary>Gets whether the range is a single value.</summary>
    public bool IsPoint => Min == Max;
}

/// <summary>
/// The place of a biome on the axes of the selector of its generator, which
/// the <c>&lt;Target&gt;</c> of its parameters declares. An axis that a target
/// does not name plays no part in the choice of its biome.
/// </summary>
/// <remarks>Instances are immutable. Two targets with the same ranges are equal, whatever the order they were written in.</remarks>
public sealed class BiomeTarget : IEquatable<BiomeTarget>
{
    private BiomeTarget(ImmutableArray<AxisRange> axes) => Axes = axes;

    /// <summary>Gets the target without any axis, of a biome whose generator chooses it by other means.</summary>
    public static BiomeTarget Empty { get; } = new([]);

    /// <summary>Gets the ranges, sorted by the name of their axis.</summary>
    public ImmutableArray<AxisRange> Axes { get; }

    /// <summary>Reads the <c>&lt;Target&gt;</c> of a resource, for the decoder of the biome parameters of a generator module.</summary>
    /// <param name="resource">The resource being decoded, which an error names.</param>
    /// <param name="content">The message, or <see langword="null"/> when the resource has no target.</param>
    /// <returns>The target; <see cref="Empty"/> without a message.</returns>
    /// <exception cref="WorldLoadException">The target is not valid, which an override can cause after the build.</exception>
    public static BiomeTarget Read(ResourceData resource, Schemas.BiomeTarget? content)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (content is null)
        {
            return Empty;
        }

        var problems = new List<WorldRuleProblem>();
        WorldRules.CheckTarget(content, "Target", problems);
        if (problems.Count > 0)
        {
            throw new WorldLoadException([.. problems.Select(p => new WorldProblem(resource.ObjectId, p.Message, resource.Source))]);
        }

        return Convert(content);
    }

    /// <summary>Converts a message whose rules were checked.</summary>
    internal static BiomeTarget Convert(Schemas.BiomeTarget? content) =>
        content is null ? Empty : new BiomeTarget([.. content.Axis.Select(ReadAxis).OrderBy(a => a.Axis, StringComparer.Ordinal)]);

    /// <summary>Finds the range of an axis.</summary>
    /// <param name="axis">The name of the axis.</param>
    /// <param name="range">The range.</param>
    /// <returns><see langword="false"/> when the target does not name the axis.</returns>
    public bool TryGet(string axis, out AxisRange range)
    {
        foreach (AxisRange candidate in Axes)
        {
            if (string.Equals(candidate.Axis, axis, StringComparison.Ordinal))
            {
                range = candidate;
                return true;
            }
        }

        range = default;
        return false;
    }

    /// <inheritdoc/>
    public bool Equals([NotNullWhen(true)] BiomeTarget? other) => other is not null && Axes.AsSpan().SequenceEqual(other.Axes.AsSpan());

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as BiomeTarget);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = default(HashCode);
        foreach (AxisRange axis in Axes)
        {
            hash.Add(axis);
        }

        return hash.ToHashCode();
    }

    /// <summary>Tells whether two targets have the same ranges.</summary>
    /// <param name="left">A target.</param>
    /// <param name="right">Another target.</param>
    /// <returns><see langword="true"/> when they are equal.</returns>
    public static bool operator ==(BiomeTarget? left, BiomeTarget? right) => left is null ? right is null : left.Equals(right);

    /// <summary>Tells whether two targets have different ranges.</summary>
    /// <param name="left">A target.</param>
    /// <param name="right">Another target.</param>
    /// <returns><see langword="true"/> when they differ.</returns>
    public static bool operator !=(BiomeTarget? left, BiomeTarget? right) => !(left == right);

    /// <summary>Returns the ranges.</summary>
    /// <returns>For example <c>depth 20..∞, temperature 0.3</c>.</returns>
    public override string ToString() => string.Join(", ", Axes.Select(Describe));

    private static AxisRange ReadAxis(Schemas.TargetAxis axis) => axis.HasValue
        ? new AxisRange(axis.Name, axis.Value, axis.Value)
        : new AxisRange(axis.Name, axis.HasMin ? axis.Min : double.NegativeInfinity, axis.HasMax ? axis.Max : double.PositiveInfinity);

    private static string Describe(AxisRange range) => range.IsPoint
        ? string.Create(CultureInfo.InvariantCulture, $"{range.Axis} {range.Min}")
        : string.Create(CultureInfo.InvariantCulture, $"{range.Axis} {Bound(range.Min)}..{Bound(range.Max)}");

    private static string Bound(double value) => double.IsInfinity(value) ? (value < 0 ? "-∞" : "∞") : value.ToString(CultureInfo.InvariantCulture);
}
