// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Microsoft.CodeAnalysis;

namespace Nobara.Analyzers;

/// <summary>Every diagnostic reported by the engine analyzers. All are errors.</summary>
/// <remarks>
/// Each descriptor is built with literal arguments so that the release
/// tracking of Roslyn can read its category and severity.
/// </remarks>
internal static class Descriptors
{
    private const string HotPath = "Nobara.HotPath";
    private const string StaticState = "Nobara.StaticState";
    private const string Async = "Nobara.Async";
    private const string OptionalDependency = "Nobara.OptionalDependency";
    private const string Contracts = "Nobara.Contracts";
    private const string Generation = "Nobara.Generation";
    private const string Help = "https://github.com/maelkobura/nobara.engine/blob/main/docs/reference/analyzers.md#";

    public static readonly DiagnosticDescriptor HotPathAllocation = new(
        "NOB101",
        "Managed allocation in hot path code",
        "Hot path code allocates managed memory: {0}",
        HotPath,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Code marked [HotPath] must not allocate managed memory. Use structs, spans, stackalloc, pools, or unmanaged memory.",
        Help + "nob101");

    public static readonly DiagnosticDescriptor HotPathLinq = new(
        "NOB102",
        "LINQ in hot path code",
        "Hot path code uses LINQ: {0}",
        HotPath,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Code marked [HotPath] must not use LINQ, which allocates enumerators and delegates. Write the loop explicitly.",
        Help + "nob102");

    public static readonly DiagnosticDescriptor HotPathClosure = new(
        "NOB103",
        "Capturing closure in hot path code",
        "Hot path code creates a closure: {0} captures '{1}'",
        HotPath,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Code marked [HotPath] must not use lambdas, anonymous methods, or local functions that capture variables or 'this'. Make them static and pass state explicitly.",
        Help + "nob103");

    public static readonly DiagnosticDescriptor HotPathBoxing = new(
        "NOB104",
        "Boxing in hot path code",
        "Hot path code boxes a value: {0}",
        HotPath,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Code marked [HotPath] must not box value types. Use generics, overloads for the value type, or override the object methods of the struct.",
        Help + "nob104");

    public static readonly DiagnosticDescriptor HotPathUnmarkedCall = new(
        "NOB105",
        "Hot path code calls unmarked code of the same project",
        "Hot path code calls '{0}', which is declared in this project and is not marked [HotPath]",
        HotPath,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "A method, constructor, accessor, or operator declared in the same project and called from hot path code must be marked [HotPath], directly or through its type, so that the analyzer checks it too, or [AllocatingWork] with the reason why it may allocate.",
        Help + "nob105");

    public static readonly DiagnosticDescriptor AllocatingWorkMisuse = new(
        "NOB106",
        "Invalid [AllocatingWork] mark",
        "The mark [AllocatingWork] of '{0}' is not valid: {1}",
        HotPath,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "A method marked [AllocatingWork] gives the reason why it may allocate, and is not hot path code itself.",
        Help + "nob106");

    public static readonly DiagnosticDescriptor StaticField = new(
        "NOB201",
        "Mutable static field",
        "Static field '{0}' is mutable static state",
        StaticState,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Contexts of the same process share static state. Store state in a module instance, or make the field const or static readonly with an immutable type.",
        Help + "nob201");

    public static readonly DiagnosticDescriptor StaticAssignableMember = new(
        "NOB202",
        "Assignable static property or event",
        "Static {0} '{1}' can be assigned and is mutable static state",
        StaticState,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Contexts of the same process share static state. Remove the setter, or store the value in a module instance.",
        Help + "nob202");

    public static readonly DiagnosticDescriptor StaticMutableObject = new(
        "NOB203",
        "Static readonly member of a mutable type",
        "Static readonly {0} '{1}' holds a mutable '{2}'",
        StaticState,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "A static readonly field or get-only auto-property of a mutable type, such as an array or a collection, is mutable static state. Use an immutable or frozen collection, or store the object in a module instance.",
        Help + "nob203");

    public static readonly DiagnosticDescriptor AsyncInLoop = new(
        "NOB301",
        "async in loop code",
        "{0} is async, which is not allowed in {1}",
        Async,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Code marked [HotPath] or [LoopCallback] must not be async. Run computations as jobs, and post the results of asynchronous I/O to the synchronization point of the context.",
        Help + "nob301");

    public static readonly DiagnosticDescriptor OptionalTypeOutsideIsolation = new(
        "NOB401",
        "Optional dependency used outside an isolation class",
        "'{0}' belongs to the optional dependency '{1}' and is used outside a class marked [UsesOptionalDependency(\"{1}\")]",
        OptionalDependency,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "A type of an optional dependency may only be used inside a class marked [UsesOptionalDependency] with the identifier of that dependency, so that the module loads when the dependency is absent.",
        Help + "nob401");

    public static readonly DiagnosticDescriptor OptionalTypeExposed = new(
        "NOB402",
        "Isolation class exposes an optional dependency",
        "'{0}' exposes '{1}' of the optional dependency '{2}' outside its isolation class",
        OptionalDependency,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "The base types and the non-private member signatures of an isolation class must not mention types of an optional dependency, because code outside the class would load them.",
        Help + "nob402");

    public static readonly DiagnosticDescriptor UnknownOptionalDependency = new(
        "NOB403",
        "Isolation class names an unknown optional dependency",
        "'{0}' is not an optional dependency of this module",
        OptionalDependency,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "The identifier given to [UsesOptionalDependency] must be declared as an optional dependency in module.nobara.",
        Help + "nob403");

    public static readonly DiagnosticDescriptor ContractsTypeNotAllowed = new(
        "NOB501",
        "Type not allowed in a contract assembly",
        "'{0}' is {1}; a contract assembly declares only structs, enums, and interfaces whose members are properties",
        Contracts,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "A contract assembly holds the events of a module and the types of their fields, so that other modules depend on them without depending on the module. Services, module classes, and other code stay in the module.",
        Help + "nob501");

    public static readonly DiagnosticDescriptor ContractsModuleEntry = new(
        "NOB502",
        "Module entry in a contract assembly",
        "A contract assembly is not a module and cannot name a module class with [ModuleEntry]",
        Contracts,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "A contract assembly is installed as a library and never runs as a module: its module is the project next to it, which names its module class itself.",
        Help + "nob502");

    public static readonly DiagnosticDescriptor GenerationInexactOperation = new(
        "NOB701",
        "Inexact calculation in generation code",
        "'{0}' can give another result on another processor; use {1} instead",
        Generation,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Code that generates the world gives the same bits on every processor. Use the basic operations, the square root, and the exact members of Math, and DeterministicMath for the other functions.",
        Help + "nob701");

    public static readonly DiagnosticDescriptor GenerationVectorWidth = new(
        "NOB702",
        "SIMD result that depends on the processor in generation code",
        "The result of '{0}' depends on {1}; use {2} instead",
        Generation,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Code that generates the world gives the same bits on every processor. Do not read the width of Vector<T>, and do not add the elements of a vector in an order that .NET chooses.",
        Help + "nob702");

    public static readonly DiagnosticDescriptor GenerationVaryingSource = new(
        "NOB703",
        "Value that changes between runs in generation code",
        "The value of '{0}' changes between runs or machines; {1} instead",
        Generation,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Code that generates the world depends only on the seed, the position, and the resources. Random numbers, hash codes, new identifiers, clocks, and the environment change between runs or machines.",
        Help + "nob703");

    public static readonly DiagnosticDescriptor GenerationUnorderedEnumeration = new(
        "NOB704",
        "Enumeration without a fixed order in generation code",
        "The order of the elements of '{0}' is not specified; sort them with a comparer that does not depend on the culture, or use a collection with a fixed order",
        Generation,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "Code that generates the world does not depend on the order of a hash table. Sort the elements first, or keep them in a list, an array, or a sorted collection.",
        Help + "nob704");

    public static readonly DiagnosticDescriptor GenerationUnmarkedAssembly = new(
        "NOB705",
        "Generation code in an unmarked assembly",
        "'{0}' takes part in world generation through '{1}', but its assembly is not marked [assembly: DeterministicGeneration]",
        Generation,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        "An assembly that implements a contract of world generation is marked, so that the analyzers check its code for operations that break determinism.",
        Help + "nob705");
}
