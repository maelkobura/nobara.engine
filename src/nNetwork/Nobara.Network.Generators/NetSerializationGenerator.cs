// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nobara.Network.Generators;

/// <summary>
/// Implements <c>INetSerializable&lt;T&gt;</c> for each struct marked
/// <c>[NetSerializable]</c>: full writes and reads, and differences from a
/// baseline, from the fields of the struct and their encoding attributes.
/// </summary>
/// <remarks>
/// The generated code calls only <c>BitWriter</c>, <c>BitReader</c>, and the
/// helpers of nNetwork: no reflection, no allocation, compatible with
/// ahead-of-time compilation. A struct that cannot be serialized gets
/// diagnostics <c>NOB601</c> to <c>NOB606</c> and no code.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class NetSerializationGenerator : IIncrementalGenerator
{
    /// <summary>The metadata name of the attribute that marks a serializable struct.</summary>
    public const string AttributeName = "Nobara.Network.NetSerializableAttribute";

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<GenerationResult> results = context.SyntaxProvider.ForAttributeWithMetadataName(
            AttributeName,
            static (node, _) => node is StructDeclarationSyntax or RecordDeclarationSyntax,
            static (attributeContext, cancellationToken) => TypeAnalyzer.Analyze(attributeContext, cancellationToken));

        context.RegisterSourceOutput(results, static (output, result) =>
        {
            foreach (DiagnosticInfo diagnostic in result.Diagnostics)
            {
                output.ReportDiagnostic(diagnostic.ToDiagnostic());
            }

            if (result.Type is not null)
            {
                output.AddSource(result.HintName, Emitter.Emit(result.Type));
            }
        });
    }
}
