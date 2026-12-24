// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Nobara.Analyzers;

/// <summary>
/// Reports, in assemblies marked <c>[assembly: DeterministicGeneration]</c>,
/// the calculations whose result can differ between processors: functions of
/// the platform, fused multiply-add, estimates, and SIMD reductions.
/// </summary>
/// <remarks>
/// <c>Math</c> and <c>MathF</c> are checked against a list of allowed members,
/// so a member that a later .NET adds is reported until it is reviewed. The
/// other types are checked against the names of the operations at fault.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DeterministicMathAnalyzer : DiagnosticAnalyzer
{
    private const string Numerics = "System.Numerics.";
    private const string Intrinsics = "System.Runtime.Intrinsics.";

    /// <summary>
    /// Members of <c>Math</c> and <c>MathF</c> whose result is exact, or
    /// correctly rounded as IEEE 754 requires. <c>Round</c> to a number of
    /// digits is refused separately.
    /// </summary>
    internal static readonly ImmutableHashSet<string> ExactMath = ImmutableHashSet.Create(
        "Abs", "BigMul", "BitDecrement", "BitIncrement", "Ceiling", "Clamp", "CopySign", "DivRem", "Floor", "IEEERemainder", "ILogB",
        "Max", "MaxMagnitude", "Min", "MinMagnitude", "Round", "ScaleB", "Sign", "Sqrt", "Truncate");

    /// <summary>Functions that IEEE 754 does not require to be correctly rounded, on any numeric or vector type.</summary>
    private static readonly ImmutableHashSet<string> InexactFunctions = ImmutableHashSet.Create(
        "Acos", "AcosPi", "Acosh", "Asin", "AsinPi", "Asinh", "Atan", "Atan2", "Atan2Pi", "AtanPi", "Atanh", "Cbrt", "Cos", "CosPi", "Cosh",
        "DegreesToRadians", "Exp", "Exp10", "Exp10M1", "Exp2", "Exp2M1", "ExpM1", "FusedMultiplyAdd", "Hypot", "Lerp", "Log", "Log10", "Log10P1",
        "Log2", "Log2P1", "LogP1", "Pow", "RadiansToDegrees", "RootN", "Sin", "SinCos", "SinCosPi", "SinPi", "Sinh", "Tan", "TanPi", "Tanh");

    /// <summary>Methods of the geometric vectors that .NET may compute with a fused multiply-add.</summary>
    private static readonly ImmutableHashSet<string> VectorProducts = ImmutableHashSet.Create("Cross", "Reflect", "Transform", "TransformNormal");

    /// <summary>Methods of the vectors that add their elements together.</summary>
    private static readonly ImmutableHashSet<string> Reductions = ImmutableHashSet.Create(
        "Distance", "DistanceSquared", "Dot", "Length", "LengthSquared", "Normalize", "Sum");

    /// <summary>Types whose operations are formulas that .NET does not specify.</summary>
    private static readonly ImmutableHashSet<string> CompositeTypes = ImmutableHashSet.Create(
        "System.Numerics.Complex",
        "System.Numerics.Matrix3x2",
        "System.Numerics.Matrix4x4",
        "System.Numerics.Plane",
        "System.Numerics.Quaternion",
        "System.Numerics.Tensors.TensorPrimitives");

    /// <summary>Methods of the composite types that calculate nothing.</summary>
    private static readonly ImmutableHashSet<string> CompositeAccess = ImmutableHashSet.Create(
        "Create", "Equals", "GetElement", "GetHashCode", "GetRow", "ToString", "WithElement", "WithRow", "op_Equality", "op_Inequality");

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
        Descriptors.GenerationInexactOperation,
        Descriptors.GenerationVectorWidth);

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            if (Generation.IsMarked(start.Compilation))
            {
                start.RegisterOperationAction(
                    Analyze,
                    OperationKind.Invocation,
                    OperationKind.MethodReference,
                    OperationKind.PropertyReference,
                    OperationKind.Binary,
                    OperationKind.Unary,
                    OperationKind.CompoundAssignment);
            }
        });
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        if (context.Operation is IPropertyReferenceOperation { Property: var property })
        {
            if (property.Name == "Count" && KnownNames.MetadataName(property.ContainingType) == "System.Numerics.Vector`1")
            {
                ReportWidth(context, property);
            }
            else if (property.Name is "Magnitude" or "Phase" && KnownNames.MetadataName(property.ContainingType) == "System.Numerics.Complex")
            {
                Report(context, Descriptors.GenerationInexactOperation, property, Replacement(property.Name));
            }

            return;
        }

        IMethodSymbol? method = context.Operation switch
        {
            IInvocationOperation invocation => invocation.TargetMethod,
            IMethodReferenceOperation reference => reference.Method,
            IBinaryOperation binary => binary.OperatorMethod,
            IUnaryOperation unary => unary.OperatorMethod,
            ICompoundAssignmentOperation assignment => assignment.OperatorMethod,
            _ => null,
        };

        if (method?.ContainingType is null)
        {
            return;
        }

        string type = KnownNames.MetadataName(method.ContainingType);
        if (!type.StartsWith("System.", StringComparison.Ordinal))
        {
            return;
        }

        if (Reductions.Contains(method.Name) && IsVectorType(type))
        {
            if (type == "System.Numerics.Vector")
            {
                ReportWidth(context, method);
            }
            else if (!type.StartsWith(Intrinsics, StringComparison.Ordinal) || !AddsIntegers(method))
            {
                Report(context, Descriptors.GenerationVectorWidth, method, "the order in which the elements are added, which .NET does not specify", "additions written in a fixed order");
            }
        }
        else if (IsInexact(type, method))
        {
            Report(context, Descriptors.GenerationInexactOperation, method, Replacement(method.Name));
        }
    }

    private static void ReportWidth(OperationAnalysisContext context, ISymbol member) =>
        Report(context, Descriptors.GenerationVectorWidth, member, "the vector width of the processor", "a vector of a fixed width, such as Vector128<T>");

    private static void Report(OperationAnalysisContext context, DiagnosticDescriptor descriptor, ISymbol member, params string[] arguments)
    {
        if (!Generation.IsInNameOf(context.Operation))
        {
            context.ReportDiagnostic(Diagnostic.Create(descriptor, context.Operation.Syntax.GetLocation(), [Generation.Display(member), .. arguments]));
        }
    }

    private static bool IsInexact(string type, IMethodSymbol method)
    {
        string name = method.Name;
        switch (type)
        {
            case "System.Math" or "System.MathF":
                return !ExactMath.Contains(name) || RoundsToDigits(method);
            case "System.Single" or "System.Double" or "System.Half" or "System.Runtime.InteropServices.NFloat":
                return IsInexactName(name) || RoundsToDigits(method);
            case "System.Numerics.BitOperations" or "System.Numerics.IBinaryNumber`1":
                return false;
            case "System.Numerics.BigInteger":
                return name is "Log" or "Log10";
            case "System.Numerics.Vector2" or "System.Numerics.Vector3" or "System.Numerics.Vector4":
                return IsInexactName(name) || VectorProducts.Contains(name);
        }

        if (CompositeTypes.Contains(type))
        {
            return !CompositeAccess.Contains(name) && method.MethodKind != MethodKind.Conversion;
        }

        if (type.StartsWith(Intrinsics, StringComparison.Ordinal) && type.IndexOf('.', Intrinsics.Length) >= 0)
        {
            // The instructions of one architecture, such as those of X86.Fma.
            return name.Contains("Reciprocal")
                || name.EndsWith("Estimate", StringComparison.Ordinal)
                || (IsFused(name) && method.Parameters.Any(parameter => IsFloating(parameter.Type)));
        }

        return (type.StartsWith(Numerics, StringComparison.Ordinal) || type.StartsWith(Intrinsics, StringComparison.Ordinal))
            && (IsInexactName(name) || RoundsToDigits(method));
    }

    private static bool IsInexactName(string name) =>
        InexactFunctions.Contains(name) || name.EndsWith("Estimate", StringComparison.Ordinal) || name.EndsWith("Native", StringComparison.Ordinal);

    private static bool IsFused(string name) => name.Contains("MultiplyAdd") || name.Contains("MultiplySubtract") || name.Contains("FusedMultiply");

    /// <summary>Rounding to digits scales the value, which rounds it twice; it is exact for <c>decimal</c> only.</summary>
    private static bool RoundsToDigits(IMethodSymbol method) =>
        method.Name == "Round"
        && method.Parameters.Length > 1
        && method.Parameters[1].Type.SpecialType == SpecialType.System_Int32
        && method.Parameters[0].Type.SpecialType != SpecialType.System_Decimal;

    private static bool IsVectorType(string type) => type is "System.Numerics.Vector" or "System.Numerics.Vector2" or "System.Numerics.Vector3" or "System.Numerics.Vector4"
        or "System.Runtime.Intrinsics.Vector64" or "System.Runtime.Intrinsics.Vector128" or "System.Runtime.Intrinsics.Vector256" or "System.Runtime.Intrinsics.Vector512";

    /// <summary>Returns whether a generic reduction adds integers, whose sum does not depend on the order.</summary>
    private static bool AddsIntegers(IMethodSymbol method) =>
        method.TypeArguments.Length == 1
        && method.TypeArguments[0].SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_UInt64 or SpecialType.System_IntPtr or SpecialType.System_UIntPtr;

    private static bool IsFloating(ITypeSymbol type) =>
        type.SpecialType is SpecialType.System_Single or SpecialType.System_Double
        || (type is INamedTypeSymbol named && (named.Name == "Half" || named.TypeArguments.Any(IsFloating)));

    private static string Replacement(string name)
    {
        if (IsFused(name))
        {
            return "a multiplication followed by an addition";
        }

        if (name.Contains("Reciprocal"))
        {
            return name.Contains("Sqrt") || name.Contains("SquareRoot") ? "a division by the square root" : "a division";
        }

        if (name.EndsWith("Native", StringComparison.Ordinal))
        {
            return $"'{name.Substring(0, name.Length - "Native".Length)}'";
        }

        return name switch
        {
            "Sin" or "SinPi" => "'DeterministicMath.Sin'",
            "Cos" or "CosPi" => "'DeterministicMath.Cos'",
            "SinCos" or "SinCosPi" or "Tan" or "TanPi" => "'DeterministicMath.Sin' and 'DeterministicMath.Cos'",
            "Pow" or "Cbrt" or "RootN" => "'DeterministicMath.Pow'",
            "Lerp" => "'DeterministicMath.Lerp'",
            "Round" => "a rounding to an integer",
            _ when name.StartsWith("Exp", StringComparison.Ordinal) => "'DeterministicMath.Exp'",
            _ when name.StartsWith("Log", StringComparison.Ordinal) => "'DeterministicMath.Log'",
            _ => "basic operations or 'DeterministicMath'",
        };
    }
}
