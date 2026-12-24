// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Nobara.Analyzers;

/// <summary>
/// Reports the types that implement a contract of world generation, an
/// interface or a class marked <c>[DeterministicGeneration]</c>, in an
/// assembly that is not marked itself: its code would take part in the
/// generation without being checked. A marked class is reported too, since the
/// mark of a class does not make the analyzers check it.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class GenerationMarkAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Descriptors.GenerationUnmarkedAssembly);

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            if (!Generation.IsMarked(start.Compilation))
            {
                start.RegisterSymbolAction(AnalyzeType, SymbolKind.NamedType);
            }
        });
    }

    private static void AnalyzeType(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind is TypeKind.Class or TypeKind.Struct && FindContract(type) is { } contract)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Descriptors.GenerationUnmarkedAssembly,
                type.Locations[0],
                type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                contract.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
        }
    }

    private static INamedTypeSymbol? FindContract(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (KnownNames.HasAttribute(current, KnownNames.DeterministicGeneration))
            {
                return current;
            }
        }

        return type.AllInterfaces.FirstOrDefault(@interface => KnownNames.HasAttribute(@interface, KnownNames.DeterministicGeneration));
    }
}
