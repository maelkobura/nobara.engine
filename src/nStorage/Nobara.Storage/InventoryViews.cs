// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Network;

namespace Nobara.Storage;

/// <summary>What a client receives of an inventory that its server opens to it.</summary>
public enum InventoryAccess
{
    /// <summary>Everything but the sections marked <see cref="SectionLayout.OwnerOnly"/>: a player who opens a container, or searches another one.</summary>
    Viewer,

    /// <summary>Every section: the player whose inventory it is.</summary>
    Owner,
}

/// <summary>
/// An inventory that a server sends to a client, from
/// <see cref="IInventories.Open"/>. Dispose it to close the inventory; the
/// client keeps receiving it while it holds another view.
/// </summary>
public sealed class InventoryView : IDisposable
{
    private readonly InventoryServer _server;
    private readonly InventoryViews.Viewer _viewer;
    private bool _disposed;

    internal InventoryView(InventoryServer server, Inventory inventory, InventoryViews.Viewer viewer, InventoryAccess access)
    {
        _server = server;
        _viewer = viewer;
        Inventory = inventory;
        Access = access;
    }

    /// <summary>Gets the inventory.</summary>
    public Inventory Inventory { get; }

    /// <summary>Gets the client.</summary>
    public NetworkConnection Connection => _viewer.Connection;

    /// <summary>Gets what the view gives access to.</summary>
    public InventoryAccess Access { get; }

    /// <summary>Gets whether the view ended: disposed, or its connection closed, or the inventory did (<see cref="Inventory.IsClosed"/>), or the session of the world ended.</summary>
    public bool IsRevoked => _disposed || _viewer.IsRevoked;

    /// <summary>Ends the view. Calling it again does nothing.</summary>
    /// <exception cref="InvalidOperationException">A transaction is being evaluated.</exception>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (!_viewer.IsRevoked)
        {
            _server.Close(Inventory, _viewer, Access);
        }

        _disposed = true;
    }
}

/// <summary>
/// The replication of one inventory of a server. Those who receive every
/// section and the others subscribe to two objects; one is enough when the
/// layout hides nothing.
/// </summary>
internal sealed class InventoryViews(Inventory inventory)
{
    /// <summary>Gets the inventory.</summary>
    public Inventory Inventory { get; } = inventory;

    /// <summary>Gets whether the layout has a section for the owners only.</summary>
    public bool Hides { get; } = inventory.Layout.Sections.Any(s => s.OwnerOnly);

    /// <summary>Gets or sets the object with every section, while someone receives it.</summary>
    public ReplicatedByteObject? Whole { get; set; }

    /// <summary>Gets or sets the object without the sections of the owners, while someone receives it.</summary>
    public ReplicatedByteObject? Partial { get; set; }

    /// <summary>Gets the connections with at least one view.</summary>
    public List<Viewer> Viewers { get; } = [];

    /// <summary>A connection that receives the inventory, and its views.</summary>
    public sealed class Viewer(NetworkConnection connection)
    {
        private readonly int[] _views = new int[2];

        public NetworkConnection Connection { get; } = connection;

        /// <summary>Gets or sets the last version that a request of this client did not make.</summary>
        public ulong Others { get; set; }

        /// <summary>Gets or sets the subscription to one of the two objects.</summary>
        public ObjectSubscription? Subscription { get; set; }

        public bool IsRevoked => Subscription is null or { IsRevoked: true };

        public bool HasViews => _views[0] + _views[1] > 0;

        /// <summary>Gets whether one view at least is that of an owner.</summary>
        public bool IsOwner => _views[(int)InventoryAccess.Owner] > 0;

        public void Add(InventoryAccess access, int views) => _views[(int)access] += views;
    }
}
