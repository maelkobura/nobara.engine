// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Nobara.Network.Generators;

/// <summary>What the generator learned of one marked struct: its code to emit, or the diagnostics that prevent it.</summary>
/// <param name="HintName">The name of the generated file.</param>
/// <param name="Type">The struct, or <see langword="null"/> when a diagnostic prevents the generation.</param>
/// <param name="Diagnostics">The diagnostics to report.</param>
internal sealed record GenerationResult(string HintName, TypeModel? Type, EquatableArray<DiagnosticInfo> Diagnostics);

/// <summary>A marked struct to generate the serialization of.</summary>
/// <param name="Namespace">Its namespace, empty for the global namespace.</param>
/// <param name="Containers">The declarations of its containing types, outermost first, such as <c>partial class Outer</c>.</param>
/// <param name="Declaration">Its own partial declaration, such as <c>partial struct Pose</c>.</param>
/// <param name="FullName">Its fully qualified name, with <c>global::</c>.</param>
/// <param name="Fields">Its serialized fields, in declaration order.</param>
internal sealed record TypeModel(
    string Namespace,
    EquatableArray<string> Containers,
    string Declaration,
    string FullName,
    EquatableArray<FieldModel> Fields);

/// <summary>The generated code of one serialized field.</summary>
/// <param name="Write">The statement that writes <c>value.Field</c>.</param>
/// <param name="Read">The statement that reads into <c>value.Field</c>.</param>
/// <param name="Changed">The expression that is true when <c>value.Field</c> would be written differently from <c>baseline.Field</c>.</param>
/// <param name="WriteDelta">The statement that writes the field when it changed.</param>
/// <param name="ReadDelta">The statement that reads the field when it changed.</param>
/// <param name="MaxBits">The largest number of bits of a full write, when it is a constant.</param>
/// <param name="MaxBitsExpression">The expression of the largest number of bits of a full write, when it is not a constant.</param>
/// <param name="MaxDeltaBitsExpression">The expression of the largest number of bits of a difference, after its change bit, when it is not a constant.</param>
/// <param name="StaticField">A static field the code uses, such as a quantization, or <see langword="null"/>.</param>
internal sealed record FieldModel(
    string Write,
    string Read,
    string Changed,
    string WriteDelta,
    string ReadDelta,
    int MaxBits,
    string? MaxBitsExpression,
    string? MaxDeltaBitsExpression,
    string? StaticField);

/// <summary>A diagnostic, kept in a form the incremental pipeline can compare.</summary>
/// <param name="Id">The identifier of its descriptor.</param>
/// <param name="Location">Where to report it.</param>
/// <param name="Arguments">The arguments of its message.</param>
internal sealed record DiagnosticInfo(string Id, LocationInfo? Location, EquatableArray<string> Arguments)
{
    public Diagnostic ToDiagnostic()
    {
        DiagnosticDescriptor descriptor = Id switch
        {
            "NOB601" => Descriptors.InvalidType,
            "NOB602" => Descriptors.UnsupportedField,
            "NOB603" => Descriptors.InvalidBounds,
            "NOB604" => Descriptors.InapplicableAttribute,
            "NOB605" => Descriptors.NotUnmanaged,
            _ => Descriptors.UnsupportedMember,
        };
        return Diagnostic.Create(descriptor, Location?.ToLocation(), Arguments.ToArray());
    }
}

/// <summary>A location in a source file, kept in a form the incremental pipeline can compare.</summary>
/// <param name="Path">The path of the file.</param>
/// <param name="Span">The span in the file.</param>
/// <param name="LineSpan">The lines and columns of the span.</param>
internal sealed record LocationInfo(string Path, TextSpan Span, LinePositionSpan LineSpan)
{
    public static LocationInfo? From(Location? location)
    {
        if (location is null || location.SourceTree is null)
        {
            return null;
        }

        return new LocationInfo(location.SourceTree.FilePath, location.SourceSpan, location.GetLineSpan().Span);
    }

    public Location ToLocation() => Location.Create(Path, Span, LineSpan);
}

/// <summary>An immutable array compared by its elements, so that the models of the pipeline compare by value.</summary>
/// <typeparam name="T">The type of the elements.</typeparam>
internal readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, IEnumerable<T>
    where T : IEquatable<T>
{
    private readonly T[]? _items;

    public EquatableArray(T[] items) => _items = items;

    public int Length => _items?.Length ?? 0;

    public T this[int index] => _items![index];

    public T[] ToArray() => _items is null ? [] : (T[])_items.Clone();

    public bool Equals(EquatableArray<T> other)
    {
        T[] a = _items ?? [];
        T[] b = other._items ?? [];
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (!a[i].Equals(b[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

    public override int GetHashCode()
    {
        int hash = 17;
        foreach (T item in _items ?? [])
        {
            hash = (hash * 31) + item.GetHashCode();
        }

        return hash;
    }

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)(_items ?? [])).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
