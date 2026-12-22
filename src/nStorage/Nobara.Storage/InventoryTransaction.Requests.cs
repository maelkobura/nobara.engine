// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Network;

namespace Nobara.Storage;

/// <summary>The transactions that a client asks its server for: what it may ask, their bytes, and their replay.</summary>
public sealed partial class InventoryTransaction
{
    /// <summary>The most operations of a transaction that a client sends to its server.</summary>
    public const int MaxRequestOperations = 32;

    /// <summary>The most inventories that a request names.</summary>
    internal const int MaxRequestInventories = 16;

    /// <summary>Finds what a client calls an inventory on the wire.</summary>
    internal delegate ReplicatedObjectId ObjectOf(Inventory inventory);

    /// <summary>
    /// Finds the inventory that a client names, when it receives it, whether
    /// it receives every section, and the last version that this client did
    /// not make.
    /// </summary>
    internal delegate Inventory? InventoryOf(ReplicatedObjectId id, out bool whole, out ulong others);

    /// <summary>Copies the operations and the versions required of another transaction.</summary>
    internal void CopyFrom(InventoryTransaction other)
    {
        Clear();
        _operations.AddRange(other._operations);
        _versions.AddRange(other._versions);
    }

    /// <summary>
    /// Runs a predicted transaction again on what the server sent since, and
    /// adds its writes to the others; it writes nothing when it is refused.
    /// Nobody is notified.
    /// </summary>
    internal bool Replay(InventoryCause cause, List<SlotWrite> layer)
    {
        _running = true;
        bool accepted = false;
        _outcomes.Clear();
        try
        {
            accepted = Evaluate(cause).IsAccepted;
            if (accepted)
            {
                layer.AddRange(_writes);
                foreach ((Inventory inventory, _, _) in _changed)
                {
                    inventory.Advance();
                }
            }
        }
        finally
        {
            if (!accepted)
            {
                GoBack(0);
            }

            _writes.Clear();
            _touched.Clear();
            _seen.Clear();
            _changes.Clear();
            _changed.Clear();
            _running = false;
        }

        return accepted;
    }

    /// <summary>Writes the transaction for the server.</summary>
    /// <returns>An inventory that the transaction names.</returns>
    internal ReplicatedObjectId Write(ref BitWriter writer, ObjectOf objectOf)
    {
        var inventories = new RequestInventories();
        foreach (Operation operation in _operations)
        {
            if (operation.From.Section is { } from)
            {
                inventories.Add(from.Inventory);
            }

            if (operation.To.Section is { } to)
            {
                inventories.Add(to.Inventory);
            }
        }

        foreach ((Inventory inventory, _) in _versions)
        {
            inventories.Add(inventory);
        }

        writer.WriteVarUInt32((uint)inventories.Count);
        for (int i = 0; i < inventories.Count; i++)
        {
            writer.WriteVarUInt32(objectOf(inventories[i]).Value);
        }

        writer.WriteVarUInt32((uint)_versions.Count);
        foreach ((Inventory inventory, ulong version) in _versions)
        {
            writer.WriteVarUInt32((uint)inventories.IndexOf(inventory));

            // The version received, and the predictions on top of it.
            ulong received = Math.Min(inventory.ReceivedVersion, version);
            writer.WriteVarUInt64(received);
            writer.WriteVarUInt64(version - received);
        }

        writer.WriteVarUInt32((uint)_operations.Count);
        foreach (Operation operation in _operations)
        {
            writer.WriteRanged((int)operation.Kind, (int)Kind.Move, (int)Kind.Rotate);
            WriteSlot(ref writer, operation.From, inventories);
            if (operation.Kind == Kind.Rotate)
            {
                continue;
            }

            WriteSlot(ref writer, operation.To, inventories);
            if (operation.Kind is Kind.Move or Kind.Split)
            {
                writer.WriteVarUInt32((uint)operation.Count);
                writer.WriteRanged(operation.Rotated switch { null => 0, false => 1, true => 2 }, 0, 2);
            }

            if (operation.Kind is Kind.Move or Kind.Merge)
            {
                writer.WriteBool(operation.Mode == TransferMode.UpTo);
            }
        }

        return objectOf(inventories[0]);
    }

    /// <summary>Reads the transaction that a client asks for, into this empty one.</summary>
    /// <param name="reader">The bytes of the client, which nothing guarantees.</param>
    /// <param name="inventoryOf">Gives the inventories that the client receives.</param>
    /// <returns><see cref="IntentOutcome.Accepted"/> when it can run; <see cref="IntentOutcome.Refused"/> when it names an inventory or a section that the client does not receive.</returns>
    internal IntentOutcome Read(ref BitReader reader, InventoryOf inventoryOf)
    {
        uint count = reader.ReadVarUInt32();
        if (reader.HasError || count is 0 or > MaxRequestInventories)
        {
            return IntentOutcome.Malformed;
        }

        // The bytes are read to their end even once refused: malformed ones count against the client.
        bool refused = false;
        Span<bool> whole = stackalloc bool[(int)count];
        Span<ulong> others = stackalloc ulong[(int)count];
        var inventories = new RequestInventories();
        for (int i = 0; i < whole.Length; i++)
        {
            Inventory? inventory = inventoryOf(new ReplicatedObjectId(reader.ReadVarUInt32()), out whole[i], out others[i]);
            inventories.Append(inventory);
            refused |= inventory is null;
        }

        uint versions = reader.ReadVarUInt32();
        if (reader.HasError || versions > MaxRequestInventories)
        {
            return IntentOutcome.Malformed;
        }

        for (uint i = 0; i < versions; i++)
        {
            uint index = reader.ReadVarUInt32();
            ulong received = reader.ReadVarUInt64();
            ulong predicted = reader.ReadVarUInt64();
            if (reader.HasError || index >= count)
            {
                return IntentOutcome.Malformed;
            }

            if (inventories.Get((int)index) is { } inventory)
            {
                // The same number may come from the change of another client in place of a refused prediction.
                RequireVersion(inventory, unchecked(received + predicted));
                refused |= others[(int)index] > received;
            }
        }

        uint operations = reader.ReadVarUInt32();
        if (reader.HasError || operations is 0 or > MaxRequestOperations)
        {
            return IntentOutcome.Malformed;
        }

        for (uint i = 0; i < operations; i++)
        {
            var kind = (Kind)reader.ReadRanged((int)Kind.Move, (int)Kind.Rotate);
            if (!ReadSlot(ref reader, inventories, whole, anywhere: false, out InventorySlot from, ref refused))
            {
                return IntentOutcome.Malformed;
            }

            InventorySlot to = default;
            uint moved = Whole;
            bool? rotated = null;
            TransferMode mode = TransferMode.Exact;
            if (kind != Kind.Rotate && !ReadSlot(ref reader, inventories, whole, anywhere: kind == Kind.Move, out to, ref refused))
            {
                return IntentOutcome.Malformed;
            }

            if (kind is Kind.Move or Kind.Split)
            {
                moved = reader.ReadVarUInt32();
                rotated = reader.ReadRanged(0, 2) switch { 0 => null, 1 => false, _ => true };
            }

            if (kind is Kind.Move or Kind.Merge)
            {
                mode = reader.ReadBool() ? TransferMode.UpTo : TransferMode.Exact;
            }

            if (reader.HasError || moved > int.MaxValue || (kind == Kind.Split && moved == Whole)
                || (kind == Kind.Rotate && from.Section is { Layout.Kind: not SectionKind.Grid }))
            {
                return IntentOutcome.Malformed;
            }

            if (!refused)
            {
                Add(new Operation(kind, from, to, default, (int)moved, mode, rotated));
            }
        }

        // Only zero bits up to the end of the last byte are left.
        int padding = reader.RemainingBits;
        if (padding >= 8 || reader.ReadBits(padding) != 0)
        {
            return IntentOutcome.Malformed;
        }

        return refused ? IntentOutcome.Refused : IntentOutcome.Accepted;
    }

    private static void WriteSlot(ref BitWriter writer, InventorySlot slot, in RequestInventories inventories)
    {
        writer.WriteVarUInt32((uint)inventories.IndexOf(slot.Section.Inventory));
        writer.WriteVarUInt32((uint)slot.Section.Index);
        writer.WriteVarUInt32((uint)(slot.Index + 1));
    }

    private static bool ReadSlot(ref BitReader reader, in RequestInventories inventories, scoped ReadOnlySpan<bool> whole, bool anywhere, out InventorySlot slot, ref bool refused)
    {
        slot = default;
        uint index = reader.ReadVarUInt32();
        uint section = reader.ReadVarUInt32();
        uint number = reader.ReadVarUInt32();
        if (reader.HasError || index >= (uint)whole.Length || (number == 0 && !anywhere))
        {
            return false;
        }

        if (inventories.Get((int)index) is not { } inventory)
        {
            return true;
        }

        if (section >= (uint)inventory.Sections.Count || number > (uint)inventory.Sections[(int)section].Size)
        {
            return false;
        }

        slot = new InventorySlot(inventory.Sections[(int)section], (int)number - 1);
        refused |= slot.Section.Layout.OwnerOnly && !whole[(int)index];
        return true;
    }

    /// <summary>Tells whether applying the transaction asks the server: it names inventories received from it.</summary>
    /// <exception cref="InvalidOperationException">A server accepts no such request.</exception>
    private bool IsRequest()
    {
        if (_inventories.Client is null)
        {
            return false;
        }

        bool received = false;
        bool local = false;
        bool creates = false;
        var inventories = new RequestInventories();
        foreach (Operation operation in _operations)
        {
            creates |= operation.Kind is Kind.Insert or Kind.Extract;
            if (operation.From.Section is { } from)
            {
                Note(from.Inventory, ref inventories);
            }

            if (operation.To.Section is { } to)
            {
                Note(to.Inventory, ref inventories);
            }
        }

        foreach ((Inventory inventory, _) in _versions)
        {
            Note(inventory, ref inventories);
        }

        if (!received)
        {
            return false;
        }

        string? problem = creates ? "it only moves items that the inventories hold, and neither inserts nor extracts"
            : _ignoreDirections ? "it follows the directions of the slots"
            : local ? "it names only inventories that the client received"
            : _operations.Count > MaxRequestOperations ? $"it has at most {MaxRequestOperations} operations"
            : inventories.IsFull || _versions.Count > MaxRequestInventories ? $"it names at most {MaxRequestInventories} inventories"
            : null;
        return problem is null ? true : throw new InvalidOperationException($"The transaction is a request to the server: {problem}.");

        void Note(Inventory inventory, ref RequestInventories known)
        {
            received |= inventory.IsReceived;
            local |= !inventory.IsReceived;
            known.Add(inventory);
        }
    }

    // On a client, what the server would refuse for reasons that the inventories do not hold.
    private TransactionResult CheckReceived()
    {
        if (_inventories.Client is null)
        {
            return default;
        }

        foreach ((Inventory inventory, _) in _versions)
        {
            if (inventory.IsClosed)
            {
                return new TransactionResult(TransactionRefusal.Unavailable);
            }
        }

        for (int i = 0; i < _operations.Count; i++)
        {
            Operation operation = _operations[i];
            if (operation.From.Section is { Inventory.IsClosed: true } || operation.To.Section is { Inventory.IsClosed: true })
            {
                return new TransactionResult(TransactionRefusal.Unavailable);
            }

            if (operation.From.Section is { IsHidden: true } || operation.To.Section is { IsHidden: true })
            {
                return new TransactionResult(TransactionRefusal.Hidden, i);
            }
        }

        return default;
    }

    /// <summary>The inventories that a request names, each once, without allocating.</summary>
    private struct RequestInventories
    {
        private Slots _slots;

        public int Count { get; private set; }

        /// <summary>Gets whether one inventory at least did not fit.</summary>
        public bool IsFull { get; private set; }

        public readonly Inventory this[int index] => _slots[index]!;

        public readonly Inventory? Get(int index) => _slots[index];

        public readonly int IndexOf(Inventory inventory)
        {
            for (int i = 0; i < Count; i++)
            {
                if (ReferenceEquals(_slots[i], inventory))
                {
                    return i;
                }
            }

            return -1;
        }

        public void Add(Inventory inventory)
        {
            if (IndexOf(inventory) < 0)
            {
                Append(inventory);
            }
        }

        public void Append(Inventory? inventory)
        {
            if (Count == MaxRequestInventories)
            {
                IsFull = true;
                return;
            }

            _slots[Count++] = inventory;
        }

        [System.Runtime.CompilerServices.InlineArray(MaxRequestInventories)]
        private struct Slots
        {
            private Inventory? _first;
        }
    }
}
