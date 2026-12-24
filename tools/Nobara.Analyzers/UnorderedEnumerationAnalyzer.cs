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
/// the enumeration of collections whose order is not specified, such as
/// <c>Dictionary</c> and <c>HashSet</c>.
/// </summary>
/// <remarks>
/// A collection is enumerated by <c>foreach</c>, by a spread element, by the
/// methods that copy it, and wherever it is converted to an enumerable
/// interface, which covers LINQ and the constructors of other collections. A
/// consumer that sorts the elements, or whose result has no order either, is
/// not reported, unless it sorts strings in the order of the culture.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UnorderedEnumerationAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> UnorderedTypes = ImmutableHashSet.Create(
        "System.Collections.Generic.Dictionary`2",
        "System.Collections.Generic.Dictionary`2+KeyCollection",
        "System.Collections.Generic.Dictionary`2+ValueCollection",
        "System.Collections.Generic.HashSet`1",
        "System.Collections.Generic.IDictionary`2",
        "System.Collections.Generic.IReadOnlyDictionary`2",
        "System.Collections.Generic.IReadOnlySet`1",
        "System.Collections.Generic.ISet`1",
        "System.Collections.Hashtable",
        "System.Collections.IDictionary",
        "System.Collections.Concurrent.ConcurrentBag`1",
        "System.Collections.Concurrent.ConcurrentDictionary`2",
        "System.Collections.Frozen.FrozenDictionary`2",
        "System.Collections.Frozen.FrozenSet`1",
        "System.Collections.Immutable.IImmutableDictionary`2",
        "System.Collections.Immutable.IImmutableSet`1",
        "System.Collections.Immutable.ImmutableDictionary`2",
        "System.Collections.Immutable.ImmutableDictionary`2+Builder",
        "System.Collections.Immutable.ImmutableHashSet`1",
        "System.Collections.Immutable.ImmutableHashSet`1+Builder",
        "System.Collections.ObjectModel.ReadOnlyDictionary`2",
        "System.Collections.ObjectModel.ReadOnlyDictionary`2+KeyCollection",
        "System.Collections.ObjectModel.ReadOnlyDictionary`2+ValueCollection",
        "System.Collections.ObjectModel.ReadOnlySet`1");

    private static readonly ImmutableHashSet<string> EnumerableInterfaces = ImmutableHashSet.Create(
        "System.Collections.ICollection",
        "System.Collections.IEnumerable",
        "System.Collections.Generic.ICollection`1",
        "System.Collections.Generic.IEnumerable`1",
        "System.Collections.Generic.IReadOnlyCollection`1");

    /// <summary>Collections that sort what they receive.</summary>
    private static readonly ImmutableHashSet<string> SortedTypes = ImmutableHashSet.Create(
        "System.Collections.Generic.SortedDictionary`2",
        "System.Collections.Generic.SortedList`2",
        "System.Collections.Generic.SortedSet`1",
        "System.Collections.Immutable.ImmutableSortedDictionary`2",
        "System.Collections.Immutable.ImmutableSortedSet`1");

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Descriptors.GenerationUnorderedEnumeration);

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            if (Generation.IsMarked(start.Compilation))
            {
                start.RegisterOperationAction(AnalyzeLoop, OperationKind.Loop);
                start.RegisterOperationAction(AnalyzeSpread, OperationKind.Spread);
                start.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
                start.RegisterOperationAction(AnalyzeConversion, OperationKind.Conversion);
                start.RegisterOperationAction(AnalyzeElementsProperty, OperationKind.PropertyReference);
            }
        });
    }

    private static void AnalyzeLoop(OperationAnalysisContext context)
    {
        if (context.Operation is IForEachLoopOperation loop)
        {
            ReportIfUnordered(context, loop.Collection);
        }
    }

    private static void AnalyzeSpread(OperationAnalysisContext context)
    {
        var spread = (ISpreadOperation)context.Operation;
        if (!IgnoresOrder(spread))
        {
            ReportIfUnordered(context, spread.Operand);
        }
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (invocation.Instance is { } instance && invocation.TargetMethod.Name is "GetEnumerator" or "CopyTo" or "ToArray" or "TryTake" or "TryPeek")
        {
            ReportIfUnordered(context, instance);
        }
    }

    private static void AnalyzeConversion(OperationAnalysisContext context)
    {
        var conversion = (IConversionOperation)context.Operation;
        if (conversion.Type is not INamedTypeSymbol target || !EnumerableInterfaces.Contains(KnownNames.MetadataName(target)))
        {
            return;
        }

        // The loop, the spread element, or the call on the converted value reports the others.
        if (Consumer(conversion) is not (IForEachLoopOperation or ISpreadOperation or IInvocationOperation) and var consumer && !IgnoresOrder(consumer))
        {
            ReportIfUnordered(context, conversion.Operand);
        }
    }

    /// <summary>
    /// Reports the properties that give the elements of an unordered
    /// collection in a type that does not tell so, such as the
    /// <c>IEnumerable</c> of <c>IReadOnlyDictionary.Keys</c>.
    /// </summary>
    private static void AnalyzeElementsProperty(OperationAnalysisContext context)
    {
        var reference = (IPropertyReferenceOperation)context.Operation;
        if (reference.Property.Name is not ("Keys" or "Values" or "Items")
            || reference.Instance?.Type is not { } owner
            || !IsUnordered(owner)
            || IsUnordered(reference.Type)
            || Generation.IsInNameOf(reference))
        {
            return;
        }

        IOperation? consumer = Consumer(reference);
        bool reads = consumer is IPropertyReferenceOperation { Property.Name: "Count" or "Length" } or IInvocationOperation { TargetMethod.Name: "Contains" };
        if (!reads && !IgnoresOrder(consumer))
        {
            Report(context, reference, owner);
        }
    }

    private static void ReportIfUnordered(OperationAnalysisContext context, IOperation collection)
    {
        while (collection is IConversionOperation conversion)
        {
            collection = conversion.Operand;
        }

        if (IsUnordered(collection.Type))
        {
            Report(context, collection, collection.Type!);
        }
    }

    private static void Report(OperationAnalysisContext context, IOperation collection, ITypeSymbol unordered) =>
        context.ReportDiagnostic(Diagnostic.Create(
            Descriptors.GenerationUnorderedEnumeration,
            collection.Syntax.GetLocation(),
            unordered.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));

    /// <summary>Returns the operation that receives a value, past its conversions.</summary>
    private static IOperation? Consumer(IOperation value)
    {
        IOperation? parent = value.Parent;
        while (parent is IConversionOperation)
        {
            parent = parent.Parent;
        }

        return parent;
    }

    /// <summary>
    /// Returns whether the result of what receives a collection does not
    /// depend on the order of its elements. Only .NET is trusted: a method of
    /// a module may number the elements that it adds to a dictionary.
    /// </summary>
    private static bool IgnoresOrder(IOperation? consumer)
    {
        switch (consumer)
        {
            case ISpreadOperation spread:
                return HasNoOrder(spread.Parent?.Type);
            case IArgumentOperation { Parent: IObjectCreationOperation { Constructor: { } constructor } }:
                return IsOfDotNet(constructor) && HasNoOrder(constructor.ContainingType) && !SortsByCulture(constructor, constructor.ContainingType);
            case IArgumentOperation { Parent: IInvocationOperation { TargetMethod: var method } } when IsOfDotNet(method):
                if (HasNoOrder(method.ContainingType))
                {
                    return true;
                }

                bool sorts = method.Name is "Order" or "OrderDescending" && KnownNames.MetadataName(method.ContainingType) == "System.Linq.Enumerable";
                return (sorts || HasNoOrder(method.ReturnType)) && !SortsByCulture(method, method.ReturnType);
            default:
                return false;
        }
    }

    private static bool IsOfDotNet(IMethodSymbol method) => KnownNames.MetadataName(method.ContainingType).StartsWith("System.", StringComparison.Ordinal);

    /// <summary>Returns whether <paramref name="method"/> sorts strings without a comparer, so in the order of the current culture.</summary>
    private static bool SortsByCulture(IMethodSymbol method, ITypeSymbol result) =>
        !IsUnordered(result)
        && result is INamedTypeSymbol { TypeArguments: { Length: > 0 } arguments }
        && arguments[0].SpecialType == SpecialType.System_String
        && !method.Parameters.Any(parameter => parameter.Type.Name == "IComparer");

    /// <summary>Returns whether what builds or fills a collection of this type may receive its elements in any order.</summary>
    private static bool HasNoOrder(ITypeSymbol? type) => IsUnordered(type) || IsAnyOf(type, SortedTypes);

    private static bool IsUnordered(ITypeSymbol? type) => IsAnyOf(type, UnorderedTypes);

    private static bool IsAnyOf(ITypeSymbol? type, ImmutableHashSet<string> names)
    {
        for (INamedTypeSymbol? current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            if (names.Contains(KnownNames.MetadataName(current)))
            {
                return true;
            }
        }

        return false;
    }
}
