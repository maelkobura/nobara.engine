// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Google.Protobuf;
using Nobara.Core;
using Nobara.Entity;

namespace Nobara.Save;

/// <summary>
/// Converts a persistent component to the protobuf message that a save
/// stores, and back. The module that marks the component provides it, with
/// the message in a <c>.proto</c> file of its <c>Schemas</c> folder.
/// </summary>
/// <typeparam name="T">The component.</typeparam>
/// <typeparam name="TMessage">The message.</typeparam>
/// <remarks>
/// Both methods may run in a background job, while the entity world is
/// frozen: they read their arguments and nothing else of the world.
/// </remarks>
public interface IComponentConverter<T, TMessage>
    where T : unmanaged
    where TMessage : IMessage<TMessage>, new()
{
    /// <summary>Converts the value of a component into its message.</summary>
    /// <param name="value">The value.</param>
    /// <param name="references">Turns an entity that the value names into its persistent identifier.</param>
    /// <returns>The message.</returns>
    TMessage Write(in T value, PersistentReferences references);

    /// <summary>Converts a message back into the value of a component.</summary>
    /// <param name="message">The message, as the save holds it.</param>
    /// <param name="current">The value the entity has before: the one of its definition, or the default value of the component.</param>
    /// <param name="version">The version of the component that wrote the message (<see cref="PersistentComponentOptions.Version"/>), which may be older than the current one.</param>
    /// <param name="references">Finds the entity that a persistent identifier names.</param>
    /// <returns>The value.</returns>
    T Read(TMessage message, in T current, uint version, PersistentReferences references);
}

/// <summary>How a component is saved.</summary>
public sealed class PersistentComponentOptions
{
    /// <summary>
    /// Gets the version of the component, at least 1, stored with each value.
    /// Raise it when the meaning of the message changes, so that
    /// <see cref="IComponentConverter{T, TMessage}.Read"/> can tell old values apart.
    /// </summary>
    public uint Version { get; init; } = 1;

    /// <summary>
    /// Gets whether holding the component makes an entity persistent.
    /// <see langword="true"/> by default. A component that every entity may
    /// hold, such as a transform, sets it to <see langword="false"/>: it is
    /// saved with the entities that another component makes persistent, and
    /// does not make particles or projectiles persistent.
    /// </summary>
    public bool MakesEntityPersistent { get; init; } = true;
}

/// <summary>A component that is saved, as <see cref="IPersistentComponents.Mark"/> returned it.</summary>
public abstract class PersistentComponent
{
    private protected PersistentComponent(ComponentInfo info, ModuleContext module, PersistentComponentOptions options)
    {
        Info = info;
        Module = module;
        Version = options.Version;
        MakesEntityPersistent = options.MakesEntityPersistent;
    }

    /// <summary>Gets the qualified name of the component, which identifies it in a save.</summary>
    public string Name => Info.Name;

    /// <summary>Gets the handle of the component.</summary>
    public ComponentType Handle => Info.Handle;

    /// <summary>Gets the identifier of the module that marked the component, whose converter runs.</summary>
    public string ModuleId => Module.Module.Id;

    /// <summary>Gets the version of the component.</summary>
    public uint Version { get; }

    /// <summary>Gets whether holding the component makes an entity persistent.</summary>
    public bool MakesEntityPersistent { get; }

    internal ComponentInfo Info { get; }

    internal ModuleContext Module { get; }

    /// <summary>Writes the value an entity holds into the message of the component.</summary>
    internal abstract ByteString Write(EntityWorld world, EntityId entity, PersistentReferences references);

    /// <summary>Copies the value an entity holds, to compare it later; <see langword="null"/> when it lacks the component.</summary>
    internal abstract byte[]? Copy(EntityWorld world, EntityId entity);

    /// <summary>Tells whether an entity holds the value of <see cref="Copy"/> still, or still lacks the component.</summary>
    internal abstract bool IsSame(EntityWorld world, EntityId entity, byte[]? copy);

    /// <summary>Gives an entity the value of a message, adding the component when the entity lacks it.</summary>
    internal abstract void Read(EntityWorld world, EntityId entity, ByteString data, uint version, PersistentReferences references);

    /// <inheritdoc/>
    public override string ToString() => Name;
}

/// <summary>
/// The components that a save keeps. Components are opt-in: a module marks
/// each component that it wants saved, with a converter to its protobuf
/// message, and an entity is persistent when it holds at least one marked
/// component. The others, and the entities without one, are never saved.
/// Resolve it with <c>context.Resolve&lt;IPersistentComponents&gt;()</c>.
/// </summary>
/// <remarks>
/// nSave runs on servers only: a module that runs on both sides marks its
/// components on the server, where nSave is active.
/// </remarks>
public interface IPersistentComponents
{
    /// <summary>Gets the marked components, in the order they were marked.</summary>
    IReadOnlyList<PersistentComponent> Components { get; }

    /// <summary>
    /// Marks a component as persistent. Call it while the module initializes,
    /// before any entity world exists: the writes to the component are
    /// tracked from then on, so that a save point finds the entities that
    /// changed.
    /// </summary>
    /// <typeparam name="T">The component.</typeparam>
    /// <typeparam name="TMessage">Its message in a save.</typeparam>
    /// <param name="module">The module that marks it; an exception of the converter is charged to it.</param>
    /// <param name="component">The component.</param>
    /// <param name="converter">The conversion between the component and the message.</param>
    /// <param name="options">The version, and whether the component makes an entity persistent; the defaults when <see langword="null"/>.</param>
    /// <returns>The marked component.</returns>
    /// <exception cref="ArgumentException">The component is marked already, the handle is not valid in this context, or the version is 0.</exception>
    /// <exception cref="InvalidOperationException">An entity world exists, or the context started: mark components while initializing.</exception>
    PersistentComponent Mark<T, TMessage>(ModuleContext module, ComponentType<T> component, IComponentConverter<T, TMessage> converter, PersistentComponentOptions? options = null)
        where T : unmanaged
        where TMessage : IMessage<TMessage>, new();

    /// <summary>Finds a marked component by its qualified name.</summary>
    /// <param name="name">The qualified name.</param>
    /// <param name="component">The component, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when a marked component has the name.</returns>
    bool TryGet(string name, [NotNullWhen(true)] out PersistentComponent? component);

    /// <summary>Tells whether an entity is persistent: whether it holds a marked component that makes it so, or is the one of a grid that is saved.</summary>
    /// <param name="world">The world of the entity.</param>
    /// <param name="entity">The entity, alive.</param>
    /// <returns><see langword="true"/> when the entity is saved.</returns>
    bool IsPersistent(EntityWorld world, EntityId entity);
}

/// <summary>The component of one marked component: its converter, typed.</summary>
internal sealed class PersistentComponent<T, TMessage>(
    ComponentInfo info,
    ModuleContext module,
    PersistentComponentOptions options,
    ComponentType<T> component,
    IComponentConverter<T, TMessage> converter,
    IEntityWorlds worlds) : PersistentComponent(info, module, options)
    where T : unmanaged
    where TMessage : IMessage<TMessage>, new()
{
    private static readonly MessageParser<TMessage> Parser = new(static () => new TMessage());

    internal override ByteString Write(EntityWorld world, EntityId entity, PersistentReferences references)
    {
        TMessage message = converter.Write(world.Read(entity, component), references);
        return message.ToByteString();
    }

    internal override byte[]? Copy(EntityWorld world, EntityId entity)
    {
        if (!world.Has(entity, component)) return null;
        T value = world.Read(entity, component);
        return MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)).ToArray();
    }

    // Bytes, padding included: at worst, a component written with the value it had passes for a change. The default
    // equality of a struct could miss one instead, since it reads the first element only of a fixed buffer.
    internal override bool IsSame(EntityWorld world, EntityId entity, byte[]? copy)
    {
        if (copy is null || !world.Has(entity, component)) return copy is null && !world.Has(entity, component);
        T value = world.Read(entity, component);
        return MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)).SequenceEqual(copy);
    }

    internal override void Read(EntityWorld world, EntityId entity, ByteString data, uint version, PersistentReferences references)
    {
        TMessage message = Parser.ParseFrom(data);
        bool has = world.Has(entity, component);
        T current = has ? world.Read(entity, component) : worlds.GetDefault(component);
        T value = converter.Read(message, current, version, references);
        if (has)
        {
            world.Set(entity, component, value);
        }
        else
        {
            world.Add(entity, component, value);
        }
    }
}

/// <summary>The registry of the persistent components of a context.</summary>
internal sealed class PersistentComponentRegistry : IPersistentComponents
{
    private readonly List<PersistentComponent> _components = [];
    private readonly Dictionary<string, PersistentComponent> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<ComponentType, PersistentComponent> _byHandle = [];
    private IEntityWorlds? _worlds;

    public IReadOnlyList<PersistentComponent> Components => _components;

    /// <summary>Gets or sets whether marking is over: set when nSave starts.</summary>
    public bool Closed { get; set; }

    /// <summary>Gets or sets what tells whether an entity is the one of a grid that is saved.</summary>
    public Func<EntityWorld, EntityId, bool>? IsSavedGrid { get; set; }

    /// <summary>Takes the entity worlds of the context, as nSave initializes.</summary>
    public void Attach(IEntityWorlds worlds) => _worlds = worlds;

    public PersistentComponent Mark<T, TMessage>(ModuleContext module, ComponentType<T> component, IComponentConverter<T, TMessage> converter, PersistentComponentOptions? options = null)
        where T : unmanaged
        where TMessage : IMessage<TMessage>, new()
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(converter);
        options ??= new PersistentComponentOptions();
        if (options.Version == 0) throw new ArgumentException("The version of a persistent component is 1 or more.", nameof(options));
        IEntityWorlds worlds = _worlds ?? throw new InvalidOperationException($"Module '{module.Module.Id}' marks a persistent component before nSave initialized: declare a dependency on nobara.save.");
        if (Closed || worlds.Worlds.Count > 0)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' marks a persistent component after an entity world exists: mark components while the module initializes.");
        }

        ComponentInfo info = worlds.GetComponent(component);
        if (_byHandle.TryGetValue(info.Handle, out PersistentComponent? marked))
        {
            throw new ArgumentException($"The component '{info.Name}' is persistent already, marked by module '{marked.ModuleId}'.", nameof(component));
        }

        worlds.TrackChanges(component);
        var persistent = new PersistentComponent<T, TMessage>(info, module, options, component, converter, worlds);
        _components.Add(persistent);
        _byName.Add(info.Name, persistent);
        _byHandle.Add(info.Handle, persistent);
        return persistent;
    }

    public bool TryGet(string name, [NotNullWhen(true)] out PersistentComponent? component)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _byName.TryGetValue(name, out component);
    }

    public bool IsPersistent(EntityWorld world, EntityId entity)
    {
        ArgumentNullException.ThrowIfNull(world);
        foreach (PersistentComponent component in _components)
        {
            if (component.MakesEntityPersistent && world.Has(entity, component.Handle)) return true;
        }

        return IsSavedGrid?.Invoke(world, entity) == true;
    }
}
