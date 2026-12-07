// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;
using Nobara.Entity;

namespace Nobara.Network.Entities;

/// <summary>
/// The marked components of a context, on both sides, and the layouts of the
/// archetypes that hold them.
/// </summary>
internal sealed class ReplicationRegistry
{
    private readonly IEntityWorlds _worlds;
    private readonly List<ComponentReplicator> _replicators = [];
    private readonly List<MarkedComponent> _marked = [];
    private readonly Dictionary<ComponentType, int> _byComponent = [];
    private readonly Dictionary<EntityArchetype, EntityLayout> _layouts = [];
    private readonly Func<EntityArchetype, EntityLayout> _createLayout;
    private int _nextLayoutId = 1;

    public ReplicationRegistry(IEntityWorlds worlds)
    {
        _worlds = worlds;
        _createLayout = CreateLayout;
    }

    public IReadOnlyList<MarkedComponent> Marked => _marked;

    public IReadOnlyList<ComponentReplicator> Replicators
    {
        [HotPath]
        get => _replicators;
    }

    /// <summary>Gets or sets whether marking is closed: a world exists, or the module started.</summary>
    public bool Closed { get; set; }

    /// <summary>Gets the position of the marked world transform, or -1.</summary>
    public int TransformIndex { get; private set; } = -1;

    public MarkedComponent Mark<T>(ModuleContext module, ComponentType<T> component, ComponentReplication? replication)
        where T : unmanaged, INetSerializable<T> =>
        Add(module, component, replication, marked => new SerializableReplicator<T>(marked, component));

    public MarkedComponent Mark<T, TWire>(ModuleContext module, ComponentType<T> component, ComponentReplication? replication)
        where T : unmanaged
        where TWire : unmanaged, IWireForm<T, TWire>, INetSerializable<TWire> =>
        Add(module, component, replication, marked => new FormReplicator<T, TWire>(marked, component));

    /// <summary>Marks the world transform of nEntity, as the extension initializes.</summary>
    public void MarkTransform(ModuleContext module)
    {
        Mark<Core.Mathematics.WorldTransform, TransformForm>(module, _worlds.WorldTransform, new ComponentReplication { Mode = ReplicationMode.Delta });
        TransformIndex = _byComponent[_worlds.WorldTransform.Untyped];
    }

    public bool TryGetIndex(ComponentType component, out int index) => _byComponent.TryGetValue(component, out index);

    /// <summary>Gets the layout of the marked components of an archetype, made once per archetype.</summary>
    [HotPath]
    public EntityLayout GetLayout(EntityArchetype archetype)
    {
        if (_layouts.TryGetValue(archetype, out EntityLayout? layout))
        {
            return layout;
        }

        return _createLayout(archetype);
    }

    /// <summary>Forgets the layouts of the archetypes, at the end of a world session, when their worlds are gone.</summary>
    public void ClearLayouts() => _layouts.Clear();

    public string[] ComponentNames()
    {
        string[] names = new string[_marked.Count];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = _marked[i].Name;
        }

        return names;
    }

    // The rare path of a layout: the first time an archetype holds a replicated entity.
    private EntityLayout CreateLayout(EntityArchetype archetype)
    {
        var indices = new List<int>();
        for (int i = 0; i < _replicators.Count; i++)
        {
            if (archetype.Has(_replicators[i].Marked.Component))
            {
                indices.Add(i);
            }
        }

        // Archetypes that differ only by components that are not marked share a layout: moving
        // between them does not make the clients create the entity again.
        EntityLayout? layout = null;
        foreach (EntityLayout known in _layouts.Values)
        {
            if (known.Components.AsSpan().SequenceEqual(indices.ToArray()))
            {
                layout = known;
                break;
            }
        }

        layout ??= EntityLayout.Create(_nextLayoutId++, indices, _replicators);
        _layouts.Add(archetype, layout);
        return layout;
    }

    /// <summary>The most components marked in a context: a client tracks the changed ones of an entity in 64 bits.</summary>
    public const int MaxMarked = 64;

    private MarkedComponent Add(ModuleContext module, ComponentType component, ComponentReplication? replication, Func<MarkedComponent, ComponentReplicator> create)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (Closed || _worlds.Worlds.Count > 0)
        {
            throw new InvalidOperationException(
                $"Module '{module.Module.Id}' marks a component for replication too late: mark components while the module initializes, before any entity world exists.");
        }

        ComponentInfo info = _worlds.GetComponent(component);
        if (_byComponent.ContainsKey(component))
        {
            throw new ArgumentException($"Component '{info.Name}' is marked for replication already.", nameof(component));
        }

        if (_marked.Count >= MaxMarked)
        {
            throw new InvalidOperationException($"Module '{module.Module.Id}' cannot mark component '{info.Name}': {MaxMarked} components are marked for replication already.");
        }

        replication ??= new ComponentReplication();
        if (!Enum.IsDefined(replication.Mode) || !Enum.IsDefined(replication.Audience))
        {
            throw new ArgumentException("The mode or the audience of the replication is not defined.", nameof(replication));
        }

        // The changes of a marked component are what the server reads to find what to send.
        _worlds.TrackChanges(component);
        var marked = new MarkedComponent(_marked.Count, component, info.Name, module.Module.Id, replication.Mode, replication.Audience);
        _byComponent.Add(component, marked.Index);
        _marked.Add(marked);
        _replicators.Add(create(marked));
        return marked;
    }
}

/// <summary>
/// The marked components of an archetype, in the order of their marking, and
/// where their forms on the wire sit in the state of an entity.
/// </summary>
internal sealed class EntityLayout
{
    private EntityLayout(int id, int[] components, int[] offsets, int size, bool hasOwnerOnly, int maxBits)
    {
        Id = id;
        Components = components;
        Offsets = offsets;
        Size = size;
        HasOwnerOnly = hasOwnerOnly;
        MaxBits = maxBits;
    }

    /// <summary>Gets a number that tells two layouts apart.</summary>
    public int Id { get; }

    /// <summary>Gets the positions of the marked components, ascending.</summary>
    public int[] Components { get; }

    /// <summary>Gets the offset of the form of each component in the state.</summary>
    public int[] Offsets { get; }

    /// <summary>Gets the size of a state, in bytes.</summary>
    public int Size { get; }

    /// <summary>Gets whether a component goes to the owner only.</summary>
    public bool HasOwnerOnly { get; }

    /// <summary>Gets the most bits that the values of the layout take in full.</summary>
    public int MaxBits { get; }

    public static EntityLayout Create(int id, List<int> indices, List<ComponentReplicator> replicators)
    {
        int[] components = [.. indices];
        int[] offsets = new int[components.Length];
        int size = 0;
        int maxBits = 0;
        bool ownerOnly = false;
        for (int i = 0; i < components.Length; i++)
        {
            ComponentReplicator replicator = replicators[components[i]];
            offsets[i] = size;

            // Forms are aligned on 8 bytes, so that each one is read where its type expects it.
            size += (replicator.WireSize + 7) & ~7;
            maxBits += Math.Max(replicator.MaxBits, replicator.MaxDeltaBits) + 1;
            ownerOnly |= replicator.Marked.Audience == ReplicationAudience.Owner;
        }

        return new EntityLayout(id, components, offsets, Math.Max(size, 8), ownerOnly, maxBits);
    }

    /// <summary>Gets whether a client receives a component of the layout.</summary>
    [HotPath]
    public static bool Receives(ComponentReplicator replicator, bool owner) => owner || replicator.Marked.Audience == ReplicationAudience.Everyone;
}
