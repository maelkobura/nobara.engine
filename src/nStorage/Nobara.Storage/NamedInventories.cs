// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network;
using Nobara.Save;
using Nobara.Storage.Records;

namespace Nobara.Storage;

/// <summary>
/// The inventories that belong to the world, by key, or to a player, by name:
/// one section of a save for each domain. The first use of an inventory makes
/// it; the others stay as the save gave them.
/// </summary>
internal sealed class NamedInventories : IInventoryOwnerKind
{
    // By player; Guid.Empty stands for the world.
    private readonly Dictionary<Guid, SortedDictionary<string, Holder>> _domains = [];
    private readonly InventoryOwners _owners;
    private readonly INetwork? _network;

    private NamedInventories(InventoryOwners owners, INetwork? network) => (_owners, _network) = (owners, network);

    /// <summary>Gets or sets what tells the save that a domain changed.</summary>
    public Action<Guid> MarkChanged { get; set; } = static _ => { };

    /// <summary>Creates the inventories of the world, or those of the players when a network is given.</summary>
    public static NamedInventories Add(InventoryOwners owners, INetwork? network)
    {
        var named = new NamedInventories(owners, network);
        owners.Add(network is null ? InventoryOwnerKind.Key : InventoryOwnerKind.Player, named);
        return named;
    }

    public InventoryLayout? LayoutOf(in InventoryOwner owner) => null;

    public InventoryHolder? Find(in InventoryOwner owner) =>
        _domains.TryGetValue(owner.Player, out SortedDictionary<string, Holder>? domain) && domain.TryGetValue(owner.Name!, out Holder? holder) ? holder : null;

    public InventoryHolder Attach(in InventoryOwner owner)
    {
        // A player who is not there may have inventories in the save: a new one would replace them.
        if (_network is not null && !_domains.ContainsKey(owner.Player) && _network.Players.Find(owner.Player) is null)
        {
            throw new InvalidOperationException($"The player {owner.Player} is not connected.");
        }

        Holder holder = Set(owner, null);
        MarkChanged(owner.Player);
        return holder;
    }

    public void OnOpened(InventoryHolder holder)
    {
    }

    public void Clear() => _domains.Clear();

    /// <summary>Copies a domain. The records in it never change.</summary>
    public InventoriesRecord Capture(Guid player)
    {
        var record = new InventoriesRecord();
        if (_domains.TryGetValue(player, out SortedDictionary<string, Holder>? domain))
        {
            foreach ((string name, Holder holder) in domain)
            {
                record.Inventories.Add(new NamedInventoryRecord { Name = name, Inventory = holder.ToRecord(_owners.Inventories.Stacks) });
            }
        }

        return record;
    }

    public void Load(Guid player, InventoriesRecord record)
    {
        foreach (NamedInventoryRecord named in record.Inventories)
        {
            Set(_network is null ? InventoryOwner.OfKey(named.Name) : InventoryOwner.OfPlayer(player, named.Name), named.Inventory ?? new InventoryRecord());
        }
    }

    public void Unload(Guid player)
    {
        if (_domains.Remove(player, out SortedDictionary<string, Holder>? domain))
        {
            foreach (Holder holder in domain.Values)
            {
                _owners.OnUnloaded(holder);
            }
        }
    }

    private Holder Set(in InventoryOwner owner, InventoryRecord? record)
    {
        if (!_domains.TryGetValue(owner.Player, out SortedDictionary<string, Holder>? domain))
        {
            _domains[owner.Player] = domain = new SortedDictionary<string, Holder>(StringComparer.Ordinal);
        }

        var holder = new Holder(this, owner, record);
        domain[owner.Name!] = holder;
        return holder;
    }

    /// <summary>One inventory of a domain.</summary>
    internal sealed class Holder(NamedInventories inventories, InventoryOwner owner, InventoryRecord? record) : InventoryHolder(record)
    {
        public override InventoryOwner Owner { get; } = owner;

        public override void MarkChanged() => inventories.MarkChanged(Owner.Player);

        public void Remove()
        {
            inventories._domains[Owner.Player].Remove(Owner.Name!);
            MarkChanged();
        }
    }
}

/// <summary>The only place where the module saves the inventories of the players and of the keys, with nSave, its optional dependency.</summary>
[UsesOptionalDependency(StorageModule.SaveModuleId)]
internal static class SavedInventories
{
    /// <summary>The name of the sections.</summary>
    public const string Name = "inventories";

    /// <summary>Registers the participants. Call it during initialization, only when nSave is active.</summary>
    public static void Add(ModuleContext context, InventoryOwners owners, INetwork network)
    {
        ISaveParticipants participants = context.Resolve<ISaveParticipants>();
        participants.AddSettling(context, owners.Flush);
        NamedInventories world = NamedInventories.Add(owners, null);
        SaveParticipant worldSection = participants.Add(context, SaveDomainKind.World, Name, new Participant(world));
        world.MarkChanged = _ => worldSection.MarkChanged(SaveDomain.World);
        NamedInventories players = NamedInventories.Add(owners, network);
        SaveParticipant playerSection = participants.Add(context, SaveDomainKind.Player, Name, new Participant(players));
        players.MarkChanged = player => playerSection.MarkChanged(SaveDomain.Of(player));
    }

    private sealed class Participant(NamedInventories inventories) : ISaveParticipant<InventoriesRecord, InventoriesRecord>
    {
        public InventoriesRecord Capture(SaveDomain domain) => inventories.Capture(domain.Player);

        public InventoriesRecord Serialize(InventoriesRecord state) => state;

        public void Load(SaveDomain domain, InventoriesRecord message, uint version) => inventories.Load(domain.Player, message);

        public void Unload(SaveDomain domain) => inventories.Unload(domain.Player);
    }
}
