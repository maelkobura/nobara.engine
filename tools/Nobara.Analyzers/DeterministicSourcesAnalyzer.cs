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
/// the values that change between runs or machines: random numbers, hash
/// codes, new identifiers, clocks, and the environment.
/// </summary>
/// <remarks>
/// A <c>GetHashCode</c> method may use hash codes: every call to it from other
/// code of the assembly is reported, so its value only serves hash tables.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DeterministicSourcesAnalyzer : DiagnosticAnalyzer
{
    private const string FromSeed = "derive the value from the seed and the position";
    private const string FixedHash = "use a hash function that the code defines";

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Descriptors.GenerationVaryingSource);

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
                    OperationKind.FieldReference,
                    OperationKind.ObjectCreation);
            }
        });
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        ISymbol? member = context.Operation switch
        {
            IInvocationOperation invocation => invocation.TargetMethod,
            IMemberReferenceOperation reference => reference.Member,
            IObjectCreationOperation creation => creation.Constructor,
            _ => null,
        };

        if (member?.ContainingType is null || Advice(member, context) is not { } advice || Generation.IsInNameOf(context.Operation))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Descriptors.GenerationVaryingSource, context.Operation.Syntax.GetLocation(), Generation.Display(member), advice));
    }

    /// <summary>Returns what to do instead of using <paramref name="member"/>, or null when its value does not vary.</summary>
    private static string? Advice(ISymbol member, OperationAnalysisContext context)
    {
        if (member is IMethodSymbol { Name: nameof(GetHashCode) } && !(member.IsStatic && member.Locations[0].IsInSource))
        {
            return IsInGetHashCode(context) ? null : FixedHash;
        }

        return KnownNames.MetadataName(member.ContainingType) switch
        {
            "System.HashCode" => IsInGetHashCode(context) ? null : FixedHash,
            "System.Random" or "System.Security.Cryptography.RandomNumberGenerator" => FromSeed,
            "System.Diagnostics.Stopwatch" or "System.Environment" or "System.TimeProvider" => FromSeed,
            "System.Guid" when member.Name is "NewGuid" or "CreateVersion7" => FromSeed,
            "System.DateTime" or "System.DateTimeOffset" when member.Name is "Now" or "UtcNow" or "Today" => FromSeed,
            _ => null,
        };
    }

    private static bool IsInGetHashCode(OperationAnalysisContext context) => context.ContainingSymbol is IMethodSymbol { Name: nameof(GetHashCode), IsStatic: false };
}
