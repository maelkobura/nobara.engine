// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Nobara.Analyzers;

/// <summary>
/// Keeps a contract assembly to the events of a module and the types of their
/// fields: structs, enums, and interfaces whose members are properties, such
/// as the marker of a cancellable event. Classes, delegates, interfaces with
/// methods, and a module entry are refused.
/// </summary>
/// <remarks>
/// The analyzer applies when the <c>NobaraProjectKind</c> build property that
/// <c>Nobara.Sdk</c> sets is <c>Contracts</c>.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ContractsAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
        Descriptors.ContractsTypeNotAllowed,
        Descriptors.ContractsModuleEntry);

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            if (IsContracts(start.Options))
            {
                start.RegisterSymbolAction(AnalyzeType, SymbolKind.NamedType);
                start.RegisterSyntaxNodeAction(AnalyzeAttribute, SyntaxKind.Attribute);
            }
        });
    }

    private static bool IsContracts(AnalyzerOptions options) =>
        options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(KnownNames.ProjectKindProperty, out string? kind)
        && string.Equals(kind, "Contracts", StringComparison.OrdinalIgnoreCase);

    private static void AnalyzeType(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        string? refused = type.TypeKind switch
        {
            TypeKind.Struct or TypeKind.Enum => null,
            TypeKind.Interface => type.GetMembers().Any(m => m is not IPropertySymbol && !(m is IMethodSymbol { AssociatedSymbol: IPropertySymbol }))
                ? "an interface with members other than properties"
                : null,
            TypeKind.Class => type.IsRecord ? "a record class" : "a class",
            TypeKind.Delegate => "a delegate",
            _ => "a type of another kind",
        };

        if (refused is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ContractsTypeNotAllowed, type.Locations[0], type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat), refused));
        }
    }

    private static void AnalyzeAttribute(SyntaxNodeAnalysisContext context)
    {
        var attribute = (AttributeSyntax)context.Node;
        if (attribute.Parent is AttributeListSyntax { Target.Identifier.ValueText: "assembly" }
            && context.SemanticModel.GetSymbolInfo(attribute, context.CancellationToken).Symbol is IMethodSymbol { ContainingType: { } type }
            && type.Name == KnownNames.ModuleEntry
            && type.ContainingNamespace.ToDisplayString() == KnownNames.Namespace)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ContractsModuleEntry, attribute.GetLocation()));
        }
    }
}
