// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using Nobara.Core;
using Nobara.Core.Resources;

namespace Nobara.World;

/// <summary>
/// What a type of generator reads for one biome: the object that the decoder
/// of its resource type makes. nWorld gives a generator every resource that
/// names it, so a module adds a biome without changing the generator.
/// </summary>
/// <remarks>
/// An implementation is immutable: every context of the process shares it,
/// and any thread reads it.
/// </remarks>
/// <example>
/// <code>
/// public sealed class HillsBiome(ResourceData resource, Schemas.HillsBiome content) : IBiomeParameters
/// {
///     public string ObjectId =&gt; resource.ObjectId;
///     public string BiomeId =&gt; content.Biome;
///     public string GeneratorId =&gt; content.Generator;
///     public BiomeTarget Target { get; } = BiomeTarget.Read(resource, content.Target);
///     public NoiseSettings Relief { get; } = NoiseSettings.Read(resource, content.Relief);
/// }
/// </code>
/// </example>
[DeterministicGeneration]
public interface IBiomeParameters
{
    /// <summary>Gets the object identifier of the parameters: <c>hillsbiome:example.worlds.plains</c>.</summary>
    string ObjectId { get; }

    /// <summary>Gets the object identifier of the <see cref="Biome"/> that they describe.</summary>
    string BiomeId { get; }

    /// <summary>Gets the object identifier of the <see cref="Generator"/> that uses them.</summary>
    string GeneratorId { get; }

    /// <summary>Gets the place of the biome on the axes of the selector, <see cref="BiomeTarget.Empty"/> without one.</summary>
    BiomeTarget Target { get; }
}

/// <summary>
/// The settings that a type of generator adds to those of every
/// <see cref="Generator"/>: the object that the decoder of its resource type
/// makes. One resource at most names each generator.
/// </summary>
/// <remarks>
/// An implementation is immutable: every context of the process shares it,
/// and any thread reads it.
/// </remarks>
[DeterministicGeneration]
public interface IGeneratorSettings
{
    /// <summary>Gets the object identifier of the settings: <c>hillssettings:example.worlds.overworld</c>.</summary>
    string ObjectId { get; }

    /// <summary>Gets the object identifier of the <see cref="Generator"/> that uses them.</summary>
    string GeneratorId { get; }
}

/// <summary>
/// A type of generator that a module registers with
/// <see cref="IGeneratorRegistry.RegisterType"/>: its name, and the resource
/// types that it reads.
/// </summary>
/// <remarks>Instances are immutable.</remarks>
/// <example>
/// <code>
/// var hills = new GeneratorType("example.terrain.hills")
///     .WithBiomeParameters&lt;HillsBiome&gt;("hillsbiome")
///     .WithSettings&lt;HillsSettings&gt;("hillssettings")
///     .WithStages(stages =&gt; stages.Add(
///         "example.terrain.shape",
///         new StageOptions { Writes = [GenerationData.Blocks] },
///         context =&gt; new HillsShape(context)));
/// </code>
/// </example>
public sealed class GeneratorType
{
    /// <summary>Creates a type that reads no resource of its own.</summary>
    /// <param name="name">The identifier of the module, a dot, and a name in lowercase: <c>example.terrain.hills</c>.</param>
    public GeneratorType(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
    }

    /// <summary>Gets the name, which the <c>&lt;Type&gt;</c> of a <c>Generator</c> resource gives.</summary>
    public string Name { get; }

    /// <summary>Gets the type prefix of the resources that hold the parameters of a biome, or <see langword="null"/>.</summary>
    public string? BiomeParametersType { get; private init; }

    /// <summary>Gets the type prefix of the resources that hold the settings of a generator, or <see langword="null"/>.</summary>
    public string? SettingsType { get; private init; }

    internal Action<StageList>? DeclareStages { get; private init; }

    internal Func<ModuleResources, IReadOnlyList<IBiomeParameters>>? ReadBiomeParameters { get; private init; }

    internal Func<ModuleResources, IReadOnlyList<IGeneratorSettings>>? ReadSettings { get; private init; }

    /// <summary>Gets the same type, which reads the parameters of its biomes from a resource type.</summary>
    /// <typeparam name="T">What the decoder of the resource type makes, exactly.</typeparam>
    /// <param name="resourceType">The type prefix, a resource type of the module: <c>hillsbiome</c>.</param>
    /// <returns>A new type.</returns>
    public GeneratorType WithBiomeParameters<T>(string resourceType)
        where T : class, IBiomeParameters
    {
        ArgumentNullException.ThrowIfNull(resourceType);
        return new GeneratorType(Name)
        {
            DeclareStages = DeclareStages,
            BiomeParametersType = resourceType,
            ReadBiomeParameters = resources => resources.GetAll<T>(resourceType),
            SettingsType = SettingsType,
            ReadSettings = ReadSettings,
        };
    }

    /// <summary>Gets the same type, which reads the settings of each generator from a resource type.</summary>
    /// <typeparam name="T">What the decoder of the resource type makes, exactly.</typeparam>
    /// <param name="resourceType">The type prefix, a resource type of the module: <c>hillssettings</c>.</param>
    /// <returns>A new type.</returns>
    public GeneratorType WithSettings<T>(string resourceType)
        where T : class, IGeneratorSettings
    {
        ArgumentNullException.ThrowIfNull(resourceType);
        return new GeneratorType(Name)
        {
            DeclareStages = DeclareStages,
            BiomeParametersType = BiomeParametersType,
            ReadBiomeParameters = ReadBiomeParameters,
            SettingsType = resourceType,
            ReadSettings = resources => resources.GetAll<T>(resourceType),
        };
    }

    /// <summary>Gets the same type, whose generators bring each chunk through stages.</summary>
    /// <param name="declare">Declares the stages of a generator, in order. nWorld calls it once for each generator, when it starts.</param>
    /// <returns>A new type.</returns>
    public GeneratorType WithStages(Action<StageList> declare)
    {
        ArgumentNullException.ThrowIfNull(declare);
        return new GeneratorType(Name)
        {
            DeclareStages = declare,
            BiomeParametersType = BiomeParametersType,
            ReadBiomeParameters = ReadBiomeParameters,
            SettingsType = SettingsType,
            ReadSettings = ReadSettings,
        };
    }

    /// <summary>Returns the name.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => Name;
}

/// <summary>
/// The registration of a type of generator. Dispose it to withdraw the type:
/// its generators stay in the registry but are no longer available.
/// </summary>
/// <remarks>The registration of a module that its error policy turned off is not active either.</remarks>
public sealed class GeneratorTypeRegistration : IDisposable
{
    private volatile bool _revoked;

    internal GeneratorTypeRegistration(ModuleContext module, GeneratorType type) => (Module, Type) = (module, type);

    /// <summary>Gets the type registered.</summary>
    public GeneratorType Type { get; }

    /// <summary>Gets whether the type can generate.</summary>
    public bool IsActive => !_revoked && Module.IsModuleActive(Module.Module.Id);

    internal ModuleContext Module { get; }

    /// <summary>Withdraws the type. A second call does nothing.</summary>
    public void Dispose() => _revoked = true;
}
