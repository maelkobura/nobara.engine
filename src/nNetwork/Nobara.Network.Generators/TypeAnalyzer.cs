// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nobara.Network.Generators;

/// <summary>Reads a marked struct and its fields into a <see cref="GenerationResult"/>.</summary>
internal static class TypeAnalyzer
{
    private const string Serializer = "global::Nobara.Network.NetSerializer.";
    private const string Comparison = "global::Nobara.Network.NetComparison.Same";

    public static GenerationResult Analyze(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        var type = (INamedTypeSymbol)context.TargetSymbol;
        var declaration = (TypeDeclarationSyntax)context.TargetNode;
        var diagnostics = new List<DiagnosticInfo>();
        LocationInfo? location = LocationInfo.From(declaration.Identifier.GetLocation());
        string hintName = HintName(type);

        CheckType(type, location, diagnostics);
        if (!type.IsUnmanagedType)
        {
            diagnostics.Add(Diagnostic("NOB605", location, type.Name));
        }

        var fields = new List<FieldModel>();
        foreach (ISymbol member in type.GetMembers())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (member is not IFieldSymbol field || field.IsStatic || field.IsConst)
            {
                continue;
            }

            bool ignored = HasAttribute(field, "NetIgnoreAttribute");
            if (field.IsImplicitlyDeclared)
            {
                if (field.AssociatedSymbol is IPropertySymbol property && !ignored)
                {
                    diagnostics.Add(Diagnostic("NOB606", LocationInfo.From(property.Locations.FirstOrDefault()), property.Name, "it is an auto-implemented property; declare a field instead"));
                }
                else if (field.AssociatedSymbol is null && !ignored)
                {
                    // The hidden field of a captured parameter of a primary constructor.
                    diagnostics.Add(Diagnostic("NOB606", location, type.Name, "a parameter of its primary constructor is captured; declare a field instead"));
                }

                continue;
            }

            if (ignored)
            {
                continue;
            }

            if (field.IsReadOnly)
            {
                diagnostics.Add(Diagnostic("NOB606", LocationInfo.From(field.Locations.FirstOrDefault()), field.Name, "the field is readonly"));
                continue;
            }

            FieldModel? model = AnalyzeField(field, context.SemanticModel.Compilation, diagnostics);
            if (model is not null)
            {
                fields.Add(model);
            }
        }

        if (diagnostics.Count > 0)
        {
            return new GenerationResult(hintName, null, new EquatableArray<DiagnosticInfo>(diagnostics.ToArray()));
        }

        var containers = new List<string>();
        for (INamedTypeSymbol? container = type.ContainingType; container is not null; container = container.ContainingType)
        {
            containers.Insert(0, "partial " + Keyword(container) + " " + container.Name);
        }

        var typeModel = new TypeModel(
            type.ContainingNamespace.IsGlobalNamespace ? string.Empty : type.ContainingNamespace.ToDisplayString(),
            new EquatableArray<string>(containers.ToArray()),
            "partial " + Keyword(type) + " " + type.Name,
            type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            new EquatableArray<FieldModel>(fields.ToArray()));
        return new GenerationResult(hintName, typeModel, new EquatableArray<DiagnosticInfo>([]));
    }

    private static void CheckType(INamedTypeSymbol type, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        if (!IsPartial(type))
        {
            diagnostics.Add(Diagnostic("NOB601", location, type.Name, "it is not partial"));
        }

        if (type.TypeParameters.Length > 0)
        {
            diagnostics.Add(Diagnostic("NOB601", location, type.Name, "it is generic"));
        }

        if (type.IsRefLikeType)
        {
            diagnostics.Add(Diagnostic("NOB601", location, type.Name, "it is a ref struct"));
        }

        for (INamedTypeSymbol? container = type.ContainingType; container is not null; container = container.ContainingType)
        {
            if (!IsPartial(container))
            {
                diagnostics.Add(Diagnostic("NOB601", location, type.Name, "its containing type '" + container.Name + "' is not partial"));
            }

            if (container.TypeParameters.Length > 0)
            {
                diagnostics.Add(Diagnostic("NOB601", location, type.Name, "its containing type '" + container.Name + "' is generic"));
            }
        }
    }

    private static FieldModel? AnalyzeField(IFieldSymbol field, Compilation compilation, List<DiagnosticInfo> diagnostics)
    {
        LocationInfo? location = LocationInfo.From(field.Locations.FirstOrDefault());
        ITypeSymbol type = field.Type;
        string typeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string member = Escape(field.Name);
        string v = "value." + member;
        string b = "baseline." + member;

        var encodings = new List<AttributeData>();
        foreach (AttributeData attribute in field.GetAttributes())
        {
            if (AttributeName(attribute) is "NetBitsAttribute" or "NetRangeAttribute" or "NetVarIntAttribute" or "NetQuantizeAttribute")
            {
                if (attribute.ConstructorArguments.Any(a => a.Kind == TypedConstantKind.Error))
                {
                    // The compiler reports the attribute itself.
                    return null;
                }

                encodings.Add(attribute);
            }
        }

        if (encodings.Count > 1)
        {
            diagnostics.Add(Diagnostic("NOB604", location, field.Name, type.ToDisplayString(), "more than one encoding attribute"));
            return null;
        }

        AttributeData? encoding = encodings.Count == 1 ? encodings[0] : null;
        string? encodingName = AttributeName(encoding);

        FieldModel? Inapplicable()
        {
            string shown = "[" + encodingName!.Substring(0, encodingName.Length - "Attribute".Length) + "]";
            diagnostics.Add(Diagnostic("NOB604", location, field.Name, type.ToDisplayString(), shown));
            return null;
        }

        FieldModel? Invalid(string reason)
        {
            diagnostics.Add(Diagnostic("NOB603", location, field.Name, reason));
            return null;
        }

        if (type.SpecialType == SpecialType.System_Boolean)
        {
            return encoding is null ? Simple("writer.WriteBool(" + v + ");", v + " = reader.ReadBool();", b + " != " + v, 1) : Inapplicable();
        }

        if (IntegerInfo.TryGet(type.SpecialType, out IntegerInfo integer))
        {
            return AnalyzeInteger(integer, typeName, encoding, v, b, Inapplicable, Invalid);
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            return encoding is null ? AnalyzeEnum((INamedTypeSymbol)type, typeName, v, b) : Inapplicable();
        }

        if (type.SpecialType == SpecialType.System_Double)
        {
            return encoding is null
                ? Simple("writer.WriteDouble(" + v + ");", v + " = reader.ReadDouble();", "!" + Comparison + "(" + b + ", " + v + ")", 64)
                : Inapplicable();
        }

        string fullName = type.ToDisplayString();
        if (type.SpecialType == SpecialType.System_Single || fullName is "System.Numerics.Vector2" or "System.Numerics.Vector3")
        {
            return AnalyzeFloat(field, fullName, type.SpecialType == SpecialType.System_Single, encoding, v, b, Inapplicable, Invalid);
        }

        if (fullName == "System.Numerics.Quaternion")
        {
            int bits = 12;
            if (encoding is not null)
            {
                if (encodingName != "NetBitsAttribute")
                {
                    return Inapplicable();
                }

                bits = (int)encoding.ConstructorArguments[0].Value!;
                if (bits < 2 || bits > 20)
                {
                    return Invalid("a quaternion takes 2 to 20 bits per component");
                }
            }

            string bitsText = bits.ToString(CultureInfo.InvariantCulture);
            return Simple(
                "writer.WriteQuaternion(" + v + ", " + bitsText + ");",
                v + " = reader.ReadQuaternion(" + bitsText + ");",
                "!" + Comparison + "(" + b + ", " + v + ", " + bitsText + ")",
                2 + (3 * bits));
        }

        if (fullName == "Nobara.Core.Mathematics.WorldPosition")
        {
            return AnalyzeWorldPosition(field, type, encoding, v, b, Inapplicable, Invalid);
        }

        if (IsSerializable(type, compilation))
        {
            if (encoding is not null)
            {
                return Inapplicable();
            }

            return new FieldModel(
                Serializer + "Write(ref writer, " + v + ");",
                Serializer + "Read(ref reader, out " + v + ");",
                Serializer + "HasChanges(" + b + ", " + v + ")",
                Serializer + "WriteDelta(ref writer, " + b + ", " + v + ");",
                Serializer + "ReadDelta(ref reader, " + b + ", out " + v + ");",
                0,
                Serializer + "MaxBitCount<" + typeName + ">()",
                Serializer + "MaxDeltaBitCount<" + typeName + ">()",
                null);
        }

        diagnostics.Add(Diagnostic("NOB602", location, field.Name, type.ToDisplayString()));
        return null;
    }

    private static FieldModel? AnalyzeInteger(
        IntegerInfo integer,
        string typeName,
        AttributeData? encoding,
        string v,
        string b,
        Func<FieldModel?> inapplicable,
        Func<string, FieldModel?> invalid)
    {
        string changed = b + " != " + v;
        switch (AttributeName(encoding))
        {
            case null:
                return Simple("writer.Write" + integer.Method + "(" + v + ");", v + " = reader.Read" + integer.Method + "();", changed, integer.Width);

            case "NetBitsAttribute":
            {
                if (integer.Signed)
                {
                    return inapplicable();
                }

                int bits = (int)encoding!.ConstructorArguments[0].Value!;
                if (bits < 1 || bits > integer.Width)
                {
                    string width = integer.Width.ToString(CultureInfo.InvariantCulture);
                    return invalid("an unsigned integer of " + width + " bits takes 1 to " + width + " bits");
                }

                string text = bits.ToString(CultureInfo.InvariantCulture);
                return Simple("writer.WriteBits(" + v + ", " + text + ");", v + " = (" + typeName + ")reader.ReadBits(" + text + ");", changed, bits);
            }

            case "NetRangeAttribute":
            {
                long min = (long)encoding!.ConstructorArguments[0].Value!;
                long max = (long)encoding.ConstructorArguments[1].Value!;
                if (max < min)
                {
                    return invalid("the largest value is smaller than the smallest");
                }

                if (min < integer.Min || max > integer.Max)
                {
                    return invalid("the bounds are out of the values of the type");
                }

                string bounds = Literal(min) + ", " + Literal(max);
                return Simple(
                    "writer.WriteRanged((long)" + v + ", " + bounds + ");",
                    v + " = (" + typeName + ")reader.ReadRanged(" + bounds + ");",
                    changed,
                    BitsFor(unchecked((ulong)(max - min))));
            }

            case "NetVarIntAttribute":
            {
                string method = (integer.Signed ? "VarInt" : "VarUInt") + (integer.Width == 64 ? "64" : "32");
                string read;
                if (integer.Width < 32)
                {
                    // A narrow field is read through a 32-bit integer, which a malformed input may fill beyond the type.
                    string local = integer.Signed ? "int" : "uint";
                    read = "{ " + local + " read = reader.Read" + method + "(); if (read < " + typeName + ".MinValue || read > " + typeName + ".MaxValue) { reader.Fail(); } " + v + " = (" + typeName + ")read; }";
                }
                else
                {
                    read = v + " = reader.Read" + method + "();";
                }

                int maxBits = integer.Width switch
                {
                    8 => 16,
                    16 => 24,
                    32 => 40,
                    _ => 80,
                };
                return Simple("writer.Write" + method + "(" + v + ");", read, changed, maxBits);
            }

            default:
                return inapplicable();
        }
    }

    private static FieldModel AnalyzeEnum(INamedTypeSymbol type, string typeName, string v, string b)
    {
        INamedTypeSymbol underlying = type.EnumUnderlyingType!;
        IntegerInfo.TryGet(underlying.SpecialType, out IntegerInfo integer);
        bool flags = type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute");
        string changed = b + " != " + v;
        string underlyingName = underlying.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        var values = new List<object>();
        foreach (ISymbol member in type.GetMembers())
        {
            if (member is IFieldSymbol { HasConstantValue: true } constant)
            {
                values.Add(constant.ConstantValue!);
            }
        }

        bool negative = integer.Signed && values.Any(x => Convert.ToInt64(x, CultureInfo.InvariantCulture) < 0);
        bool huge = !integer.Signed && values.Any(x => Convert.ToUInt64(x, CultureInfo.InvariantCulture) > long.MaxValue);
        if (flags && !negative)
        {
            ulong mask = 0;
            foreach (object x in values)
            {
                mask |= integer.Signed ? (ulong)Convert.ToInt64(x, CultureInfo.InvariantCulture) : Convert.ToUInt64(x, CultureInfo.InvariantCulture);
            }

            string text = mask.ToString(CultureInfo.InvariantCulture) + "UL";
            return Simple("writer.WriteFlags((ulong)" + v + ", " + text + ");", v + " = (" + typeName + ")reader.ReadFlags(" + text + ");", changed, BitsFor(mask));
        }

        if (!flags && !huge)
        {
            long min = 0;
            long max = 0;
            if (values.Count > 0)
            {
                min = values.Min(x => Convert.ToInt64(x, CultureInfo.InvariantCulture));
                max = values.Max(x => Convert.ToInt64(x, CultureInfo.InvariantCulture));
            }

            string bounds = Literal(min) + ", " + Literal(max);
            return Simple(
                "writer.WriteRanged((long)" + v + ", " + bounds + ");",
                v + " = (" + typeName + ")reader.ReadRanged(" + bounds + ");",
                changed,
                BitsFor(unchecked((ulong)(max - min))));
        }

        return Simple(
            "writer.Write" + integer.Method + "((" + underlyingName + ")" + v + ");",
            v + " = (" + typeName + ")reader.Read" + integer.Method + "();",
            changed,
            integer.Width);
    }

    private static FieldModel? AnalyzeFloat(
        IFieldSymbol field,
        string fullName,
        bool single,
        AttributeData? encoding,
        string v,
        string b,
        Func<FieldModel?> inapplicable,
        Func<string, FieldModel?> invalid)
    {
        int components = single ? 1 : fullName == "System.Numerics.Vector2" ? 2 : 3;
        string suffix = single ? "Single" : fullName == "System.Numerics.Vector2" ? "Vector2" : "Vector3";
        if (encoding is null)
        {
            return Simple("writer.Write" + suffix + "(" + v + ");", v + " = reader.Read" + suffix + "();", "!" + Comparison + "(" + b + ", " + v + ")", 32 * components);
        }

        if (AttributeName(encoding) != "NetQuantizeAttribute")
        {
            return inapplicable();
        }

        if (encoding.ConstructorArguments.Length != 3)
        {
            return invalid("a float or a vector takes both bounds");
        }

        float min = (float)encoding.ConstructorArguments[0].Value!;
        float max = (float)encoding.ConstructorArguments[1].Value!;
        float precision = (float)encoding.ConstructorArguments[2].Value!;
        string? error = Quantization(min, max, precision, out int bits);
        if (error is not null)
        {
            return invalid(error);
        }

        string q = QuantizationField(field);
        string write = "writer." + (single ? "WriteQuantized" : "Write" + suffix) + "(" + v + ", " + q + ");";
        string read = v + " = reader." + (single ? "ReadQuantized" : "Read" + suffix) + "(" + q + ");";
        return new FieldModel(
            write,
            read,
            "!" + Comparison + "(" + b + ", " + v + ", " + q + ")",
            write,
            read,
            bits * components,
            null,
            null,
            QuantizationDeclaration(q, Literal(min), Literal(max), Literal(precision)));
    }

    private static FieldModel? AnalyzeWorldPosition(
        IFieldSymbol field,
        ITypeSymbol type,
        AttributeData? encoding,
        string v,
        string b,
        Func<FieldModel?> inapplicable,
        Func<string, FieldModel?> invalid)
    {
        // Three signed variable-length chunk coordinates, of at most 5 groups of 8 bits each.
        const int chunkBits = 3 * 40;
        if (encoding is null)
        {
            return Simple("writer.WriteWorldPosition(" + v + ");", v + " = reader.ReadWorldPosition();", "!" + Comparison + "(" + b + ", " + v + ")", chunkBits + 96);
        }

        if (AttributeName(encoding) != "NetQuantizeAttribute")
        {
            return inapplicable();
        }

        if (encoding.ConstructorArguments.Length != 1)
        {
            return invalid("a world position takes only the precision; its bounds are those of a chunk");
        }

        float precision = (float)encoding.ConstructorArguments[0].Value!;
        string? error = Quantization(0f, ChunkSize(type), precision, out int bits);
        if (error is not null)
        {
            return invalid(error);
        }

        string q = QuantizationField(field);
        string write = "writer.WriteWorldPosition(" + v + ", " + q + ");";
        string read = v + " = reader.ReadWorldPosition(" + q + ");";
        return new FieldModel(
            write,
            read,
            "!" + Comparison + "(" + b + ", " + v + ", " + q + ")",
            write,
            read,
            chunkBits + (3 * bits),
            null,
            null,
            QuantizationDeclaration(q, "0F", "global::Nobara.Core.Mathematics.WorldPosition.ChunkSize", Literal(precision)));
    }

    private static FieldModel Simple(string write, string read, string changed, int bits) => new(write, read, changed, write, read, bits, null, null, null);

    private static string? Quantization(float min, float max, float precision, out int bits)
    {
        bits = 0;
        if (!IsFinite(min) || !IsFinite(max) || !(max > min))
        {
            return "the bounds are not finite, or the largest value is not greater than the smallest";
        }

        if (!IsFinite(precision) || !(precision > 0f))
        {
            return "the precision is not finite and greater than zero";
        }

        // The same computation as the constructor of QuantizedFloat.
        double ratio = ((double)max - min) / precision;
        double steps = Math.Max(1d, Math.Ceiling(ratio * (1d - 1e-6)));
        if (steps > uint.MaxValue)
        {
            return "the quantized value takes more than 32 bits";
        }

        bits = BitsFor((ulong)steps);
        return null;
    }

    private static string QuantizationField(IFieldSymbol field) => "__netQuantization_" + field.Name;

    private static string QuantizationDeclaration(string name, string min, string max, string precision)
        => "private static readonly global::Nobara.Network.QuantizedFloat " + name + " = new(" + min + ", " + max + ", " + precision + ");";

    private static float ChunkSize(ITypeSymbol worldPosition)
    {
        foreach (ISymbol member in worldPosition.GetMembers("ChunkSize"))
        {
            if (member is IFieldSymbol { HasConstantValue: true } constant)
            {
                return Convert.ToSingle(constant.ConstantValue, CultureInfo.InvariantCulture);
            }
        }

        return 32f;
    }

    private static bool IsSerializable(ITypeSymbol type, Compilation compilation)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Struct } named)
        {
            return false;
        }

        // A struct of the same compilation is not generated yet: its mark is enough.
        if (named.GetAttributes().Any(a => AttributeName(a) == "NetSerializableAttribute"))
        {
            return true;
        }

        INamedTypeSymbol? serializable = compilation.GetTypeByMetadataName("Nobara.Network.INetSerializable`1");
        return serializable is not null
            && named.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, serializable)
                && SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], named));
    }

    private static bool IsPartial(INamedTypeSymbol type)
    {
        foreach (SyntaxReference reference in type.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is TypeDeclarationSyntax declaration && !declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                return false;
            }
        }

        return type.DeclaringSyntaxReferences.Length > 0;
    }

    private static string Keyword(INamedTypeSymbol type) => type.TypeKind switch
    {
        TypeKind.Struct => type.IsRecord ? "record struct" : "struct",
        TypeKind.Interface => "interface",
        _ => type.IsRecord ? "record" : "class",
    };

    private static bool HasAttribute(ISymbol symbol, string name) => symbol.GetAttributes().Any(a => AttributeName(a) == name);

    private static string? AttributeName(AttributeData? attribute)
    {
        INamedTypeSymbol? type = attribute?.AttributeClass;
        return type is not null && type.ContainingNamespace?.ToDisplayString() == "Nobara.Network" ? type.Name : null;
    }

    private static string Escape(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    private static string HintName(INamedTypeSymbol type)
    {
        string name = type.ToDisplayString();
        var builder = new System.Text.StringBuilder(name.Length + 24);
        foreach (char c in name)
        {
            builder.Append(char.IsLetterOrDigit(c) || c is '.' or '_' ? c : '_');
        }

        return builder.Append(".NetSerializable.g.cs").ToString();
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    private static int BitsFor(ulong max)
    {
        int bits = 0;
        while (max != 0)
        {
            bits++;
            max >>= 1;
        }

        return bits;
    }

    private static string Literal(float value) => value.ToString("R", CultureInfo.InvariantCulture) + "F";

    private static string Literal(long value) => value.ToString(CultureInfo.InvariantCulture) + "L";

    private static DiagnosticInfo Diagnostic(string id, LocationInfo? location, params string[] arguments)
        => new(id, location, new EquatableArray<string>(arguments));

    /// <summary>What the generator needs to know of an integer type.</summary>
    private readonly struct IntegerInfo(string method, int width, bool signed, long min, long max)
    {
        public string Method { get; } = method;

        public int Width { get; } = width;

        public bool Signed { get; } = signed;

        public long Min { get; } = min;

        public long Max { get; } = max;

        public static bool TryGet(SpecialType type, out IntegerInfo info)
        {
            info = type switch
            {
                SpecialType.System_Byte => new IntegerInfo("Byte", 8, false, byte.MinValue, byte.MaxValue),
                SpecialType.System_SByte => new IntegerInfo("SByte", 8, true, sbyte.MinValue, sbyte.MaxValue),
                SpecialType.System_UInt16 => new IntegerInfo("UInt16", 16, false, ushort.MinValue, ushort.MaxValue),
                SpecialType.System_Int16 => new IntegerInfo("Int16", 16, true, short.MinValue, short.MaxValue),
                SpecialType.System_UInt32 => new IntegerInfo("UInt32", 32, false, uint.MinValue, uint.MaxValue),
                SpecialType.System_Int32 => new IntegerInfo("Int32", 32, true, int.MinValue, int.MaxValue),
                SpecialType.System_UInt64 => new IntegerInfo("UInt64", 64, false, 0, long.MaxValue),
                SpecialType.System_Int64 => new IntegerInfo("Int64", 64, true, long.MinValue, long.MaxValue),
                _ => default,
            };
            return info.Method is not null;
        }
    }
}
