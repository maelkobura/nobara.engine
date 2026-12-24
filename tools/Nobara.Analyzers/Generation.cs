// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Microsoft.CodeAnalysis;

namespace Nobara.Analyzers;

/// <summary>What the rules of deterministic generation share.</summary>
internal static class Generation
{
    /// <summary>Returns whether the assembly under analysis carries <c>[assembly: DeterministicGeneration]</c>.</summary>
    public static bool IsMarked(Compilation compilation) => KnownNames.HasAttribute(compilation.Assembly, KnownNames.DeterministicGeneration);

    /// <summary>Returns whether <paramref name="operation"/> is in the operand of <c>nameof</c>, which never runs.</summary>
    public static bool IsInNameOf(IOperation operation)
    {
        for (IOperation? current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current.Kind == OperationKind.NameOf)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns the name of a member as code writes it, such as <c>Math.Sin</c>, or the type for a constructor.</summary>
    public static string Display(ISymbol member) => member switch
    {
        IMethodSymbol { MethodKind: MethodKind.Constructor } => member.ContainingType.Name,
        IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator } => member.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
        _ => member.ContainingType.Name + "." + member.Name,
    };
}
