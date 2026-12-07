// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Entity;

namespace Nobara.Network.Entities;

/// <summary>
/// Reads, compares, writes, and applies the values of one marked component,
/// in its form on the wire. States are kept in that form, as raw bytes: the
/// server compares and writes them in jobs without touching the entities.
/// </summary>
internal abstract unsafe class ComponentReplicator
{
    protected ComponentReplicator(MarkedComponent marked, int wireSize, int maxBits, int maxDeltaBits)
    {
        Marked = marked;
        WireSize = wireSize;
        MaxBits = maxBits;
        MaxDeltaBits = maxDeltaBits;
    }

    public MarkedComponent Marked { get; }

    /// <summary>Gets the size in bytes of the form on the wire.</summary>
    public int WireSize { get; }

    public int MaxBits { get; }

    public int MaxDeltaBits { get; }

    /// <summary>Reads the component of an entity of a block into its form on the wire.</summary>
    [HotPath]
    public abstract void Capture(in ChunkView block, int row, byte* wire);

    [HotPath]
    public abstract bool HasChanges(byte* baseline, byte* value);

    [HotPath]
    public abstract void Write(ref BitWriter writer, byte* value);

    [HotPath]
    public abstract void WriteDelta(ref BitWriter writer, byte* baseline, byte* value);

    [HotPath]
    public abstract bool Read(ref BitReader reader, byte* value);

    [HotPath]
    public abstract bool ReadDelta(ref BitReader reader, byte* baseline, byte* value);

    /// <summary>Applies a form to the component of an entity, adding the component when the entity lacks it.</summary>
    [HotPath]
    public abstract void Apply(EntityWorld world, EntityId entity, byte* wire);

    /// <summary>Removes the component from an entity that has it.</summary>
    [HotPath]
    public void Remove(EntityWorld world, EntityId entity)
    {
        if (world.Has(entity, Marked.Component))
        {
            world.Remove(entity, Marked.Component);
        }
    }
}

/// <summary>A component that is its own form on the wire.</summary>
internal sealed unsafe class SerializableReplicator<T> : ComponentReplicator
    where T : unmanaged, INetSerializable<T>
{
    private readonly ComponentType<T> _component;

    public SerializableReplicator(MarkedComponent marked, ComponentType<T> component)
        : base(marked, sizeof(T), T.MaxBitCount, T.MaxDeltaBitCount)
    {
        _component = component;
    }

    public override void Capture(in ChunkView block, int row, byte* wire) => *(T*)wire = block.Read(_component)[row];

    public override bool HasChanges(byte* baseline, byte* value) => T.HasChanges(*(T*)baseline, *(T*)value);

    public override void Write(ref BitWriter writer, byte* value) => T.Write(ref writer, *(T*)value);

    public override void WriteDelta(ref BitWriter writer, byte* baseline, byte* value) => T.WriteDelta(ref writer, *(T*)baseline, *(T*)value);

    public override bool Read(ref BitReader reader, byte* value) => T.Read(ref reader, out *(T*)value);

    public override bool ReadDelta(ref BitReader reader, byte* baseline, byte* value) => T.ReadDelta(ref reader, *(T*)baseline, out *(T*)value);

    public override void Apply(EntityWorld world, EntityId entity, byte* wire)
    {
        if (world.Has(entity, _component.Untyped))
        {
            world.Set(entity, _component, *(T*)wire);
        }
        else
        {
            world.Add(entity, _component, *(T*)wire);
        }
    }
}

/// <summary>A component that travels in another form.</summary>
internal sealed unsafe class FormReplicator<T, TWire> : ComponentReplicator
    where T : unmanaged
    where TWire : unmanaged, IWireForm<T, TWire>, INetSerializable<TWire>
{
    private readonly ComponentType<T> _component;

    public FormReplicator(MarkedComponent marked, ComponentType<T> component)
        : base(marked, sizeof(TWire), TWire.MaxBitCount, TWire.MaxDeltaBitCount)
    {
        _component = component;
    }

    public override void Capture(in ChunkView block, int row, byte* wire) => *(TWire*)wire = TWire.From(block.Read(_component)[row]);

    public override bool HasChanges(byte* baseline, byte* value) => TWire.HasChanges(*(TWire*)baseline, *(TWire*)value);

    public override void Write(ref BitWriter writer, byte* value) => TWire.Write(ref writer, *(TWire*)value);

    public override void WriteDelta(ref BitWriter writer, byte* baseline, byte* value) => TWire.WriteDelta(ref writer, *(TWire*)baseline, *(TWire*)value);

    public override bool Read(ref BitReader reader, byte* value) => TWire.Read(ref reader, out *(TWire*)value);

    public override bool ReadDelta(ref BitReader reader, byte* baseline, byte* value) => TWire.ReadDelta(ref reader, *(TWire*)baseline, out *(TWire*)value);

    public override void Apply(EntityWorld world, EntityId entity, byte* wire)
    {
        if (world.Has(entity, _component.Untyped))
        {
            TWire.ApplyTo(*(TWire*)wire, ref world.Write(entity, _component));
        }
        else
        {
            T value = default;
            TWire.ApplyTo(*(TWire*)wire, ref value);
            world.Add(entity, _component, value);
        }
    }
}
