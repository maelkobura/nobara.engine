// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Resources;

namespace Nobara.World;

/// <summary>
/// The settings that a type of feature adds to those of every
/// <see cref="Feature"/>: the object that the decoder of its resource type
/// makes. One resource at most names each feature.
/// </summary>
/// <remarks>
/// An implementation is immutable: every context of the process shares it,
/// and any thread reads it.
/// </remarks>
[DeterministicGeneration]
public interface IFeatureSettings
{
    /// <summary>Gets the object identifier of the settings: <c>crystalsettings:example.worlds.blue</c>.</summary>
    string ObjectId { get; }

    /// <summary>Gets the object identifier of the <see cref="Feature"/> that uses them.</summary>
    string FeatureId { get; }
}

/// <summary>
/// A type of feature that a module registers with
/// <see cref="IGeneratorRegistry.RegisterFeatureType"/>, for the shapes that
/// the resource <c>Feature</c> does not describe. The <c>&lt;Custom&gt;</c> of
/// a feature names it.
/// </summary>
/// <remarks>Instances are immutable.</remarks>
/// <example>
/// <code>
/// var crystal = new FeatureType("example.terrain.crystal", context =&gt; new Crystal(context))
///     .WithSettings&lt;CrystalSettings&gt;("crystalsettings");
/// </code>
/// </example>
public sealed class FeatureType
{
    /// <summary>Creates a type that reads no resource of its own.</summary>
    /// <param name="name">The identifier of the module, a dot, and a name in lowercase: <c>example.terrain.crystal</c>.</param>
    /// <param name="create">
    /// Creates the shape of a feature, once, when nWorld starts. It throws an
    /// <see cref="ArgumentException"/>, whose message becomes a load error,
    /// when the settings do not suit it.
    /// </param>
    public FeatureType(string name, Func<FeatureShapeContext, IFeatureShape> create)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(create);
        Name = name;
        Create = create;
    }

    /// <summary>Gets the name, which the <c>&lt;Custom&gt;</c> of a <c>Feature</c> resource gives.</summary>
    public string Name { get; }

    /// <summary>Gets the type prefix of the resources that hold the settings of a feature, or <see langword="null"/>.</summary>
    public string? SettingsType { get; private init; }

    internal Func<FeatureShapeContext, IFeatureShape> Create { get; }

    internal Func<ModuleResources, IReadOnlyList<IFeatureSettings>>? ReadSettings { get; private init; }

    /// <summary>Gets the same type, which reads the settings of each feature from a resource type.</summary>
    /// <typeparam name="T">What the decoder of the resource type makes, exactly.</typeparam>
    /// <param name="resourceType">The type prefix, a resource type of the module: <c>crystalsettings</c>.</param>
    /// <returns>A new type.</returns>
    public FeatureType WithSettings<T>(string resourceType)
        where T : class, IFeatureSettings
    {
        ArgumentNullException.ThrowIfNull(resourceType);
        return new FeatureType(Name, Create)
        {
            SettingsType = resourceType,
            ReadSettings = resources => resources.GetAll<T>(resourceType),
        };
    }

    /// <summary>Returns the name.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => Name;
}

/// <summary>
/// The registration of a type of feature. Dispose it to withdraw the type:
/// the chunks that start afterward are generated without its features.
/// </summary>
/// <remarks>The registration of a module that its error policy turned off is not active either: the new chunks are generated without its features.</remarks>
public sealed class FeatureTypeRegistration : IDisposable
{
    private volatile bool _revoked;

    internal FeatureTypeRegistration(ModuleContext module, FeatureType type) => (Module, Type) = (module, type);

    /// <summary>Gets the type registered.</summary>
    public FeatureType Type { get; }

    /// <summary>Gets whether the features of the type can be placed.</summary>
    public bool IsActive => !_revoked && Module.IsModuleActive(Module.Module.Id);

    internal ModuleContext Module { get; }

    /// <summary>Withdraws the type. A second call does nothing.</summary>
    public void Dispose() => _revoked = true;
}
