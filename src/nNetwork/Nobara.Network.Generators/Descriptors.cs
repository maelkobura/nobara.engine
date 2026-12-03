// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Microsoft.CodeAnalysis;

namespace Nobara.Network.Generators;

/// <summary>Every diagnostic reported by the network serialization generator. All are errors.</summary>
/// <remarks>
/// Each descriptor is built with literal arguments so that the release
/// tracking of Roslyn can read its category and severity.
/// </remarks>
internal static class Descriptors
{
    private const string Category = "Nobara.Network";
    private const string Help = "https://github.com/maelkobura/nobara.engine/blob/main/docs/reference/analyzers.md#";

    public static readonly DiagnosticDescriptor InvalidType = new(
        "NOB601",
        "Serializable type must be a partial struct",
        "'{0}' cannot be serialized: {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "A type marked [NetSerializable] is a non-generic partial struct, not a ref struct, and every type that contains it is a non-generic partial type.",
        Help + "nob601");

    public static readonly DiagnosticDescriptor UnsupportedField = new(
        "NOB602",
        "Field type cannot be serialized",
        "The field '{0}' of type '{1}' cannot be serialized; mark it [NetIgnore] or use a supported type",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "The network serialization supports bool, the integer types, enumerations, float, double, Vector2, Vector3, Quaternion, WorldPosition, and other serializable structs.",
        Help + "nob602");

    public static readonly DiagnosticDescriptor InvalidBounds = new(
        "NOB603",
        "Encoding arguments are not valid",
        "The encoding of the field '{0}' is not valid: {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Bounds are ordered and within the type, a precision is positive, a number of bits fits the type, and a quantized value takes at most 32 bits.",
        Help + "nob603");

    public static readonly DiagnosticDescriptor InapplicableAttribute = new(
        "NOB604",
        "Encoding attribute does not apply to the field",
        "The field '{0}' of type '{1}' cannot use {2}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Each encoding attribute applies to some field types only, and a field takes at most one of NetBits, NetRange, NetVarInt, and NetQuantize.",
        Help + "nob604");

    public static readonly DiagnosticDescriptor NotUnmanaged = new(
        "NOB605",
        "Serializable type must be unmanaged",
        "'{0}' cannot be serialized: it holds a reference, so it is not an unmanaged type",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "A serializable struct holds no reference, even in an ignored field, so that writing and reading it allocate nothing.",
        Help + "nob605");

    public static readonly DiagnosticDescriptor UnsupportedMember = new(
        "NOB606",
        "Member cannot be read back",
        "'{0}' cannot be read back by the generated code: {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "The generated code assigns every serialized field: a serializable struct has no readonly instance field and no auto-implemented instance property.",
        Help + "nob606");
}
