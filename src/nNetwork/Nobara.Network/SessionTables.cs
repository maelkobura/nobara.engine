// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Nobara.Core;

namespace Nobara.Network;

/// <summary>
/// The session index tables of a context: lists of identifiers, such as the
/// block states or the items, that the server sends during the handshake so
/// that both sides name each entry by its index in the list for the rest of
/// the session. Indices are never saved.
/// </summary>
/// <remarks>
/// A module registers its table on both sides, under the same name, during
/// its initialization. The server sends its list; the client matches it
/// against its own, and decodes indices of the server with
/// <see cref="SessionTable.ToLocal"/>.
/// </remarks>
public interface ISessionTables
{
    /// <summary>The most entries a table may have.</summary>
    const int MaxEntries = 1 << 20;

    /// <summary>The longest identifier of an entry, in UTF-8 bytes.</summary>
    const int MaxIdentifierBytes = 256;

    /// <summary>Gets the registered tables, in the order of their registration.</summary>
    IReadOnlyList<SessionTableRegistration> Registrations { get; }

    /// <summary>Registers a table.</summary>
    /// <param name="module">The module that owns the table.</param>
    /// <param name="name">A name unique in the distribution, prefixed with the short name of the module, such as <c>blocks.states</c>.</param>
    /// <param name="identifiers">
    /// Reads the identifiers in the order of the indices of this context,
    /// at each handshake; each is unique, not empty, and at most
    /// <see cref="MaxIdentifierBytes"/> bytes long.
    /// </param>
    /// <returns>The registration, which gives the table of each connection; dispose it to remove the table from later handshakes.</returns>
    /// <exception cref="InvalidOperationException">A table of the same name is registered, or a connection exists already.</exception>
    SessionTableRegistration Register(ModuleContext module, string name, Func<IReadOnlyList<string>> identifiers);
}

/// <summary>A table registered with <see cref="ISessionTables.Register"/>.</summary>
public sealed class SessionTableRegistration : NetworkSubscription
{
    internal SessionTableRegistration(ModuleContext module, string name, Func<IReadOnlyList<string>> identifiers, int index)
    {
        Module = module;
        Name = name;
        Identifiers = identifiers;
        Index = index;
    }

    /// <summary>Gets the name of the table.</summary>
    public string Name { get; }

    internal ModuleContext Module { get; }

    internal Func<IReadOnlyList<string>> Identifiers { get; }

    internal int Index { get; }

    /// <summary>Gets the table of a connection, once the server sent it.</summary>
    /// <param name="connection">A connection of this context.</param>
    /// <returns>The table, or <see langword="null"/> before the tables arrived or for a table registered after the handshake.</returns>
    [HotPath]
    public SessionTable? GetTable(NetworkConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.GetTable(Index);
    }

    private protected override void OnRevoke()
    {
    }
}

/// <summary>
/// One session index table, as agreed on a connection: the identifiers of the
/// server by index, and how they map to the indices of this context.
/// </summary>
/// <remarks>On a server, the indices of the server are those of the context: both maps are the identity.</remarks>
public sealed class SessionTable
{
    private readonly string[] _identifiers;
    private readonly int[] _toLocal;
    private readonly int[] _toServer;

    internal SessionTable(string name, string[] identifiers, int[] toLocal, int[] toServer)
    {
        Name = name;
        _identifiers = identifiers;
        _toLocal = toLocal;
        _toServer = toServer;
    }

    /// <summary>Gets the name of the table.</summary>
    public string Name { get; }

    /// <summary>Gets the number of entries of the server.</summary>
    public int Count => _identifiers.Length;

    /// <summary>Gets the number of entries of this context.</summary>
    public int LocalCount => _toServer.Length;

    /// <summary>Gets the identifier of an entry of the server.</summary>
    /// <param name="serverIndex">An index of the server, from 0 to <see cref="Count"/> excluded.</param>
    /// <returns>The identifier.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is out of the table.</exception>
    public string GetIdentifier(int serverIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(serverIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(serverIndex, _identifiers.Length);
        return _identifiers[serverIndex];
    }

    /// <summary>Converts an index of the server into the index of the same entry in this context.</summary>
    /// <param name="serverIndex">An index received from the server.</param>
    /// <returns>The local index, or -1 when the index is out of the table.</returns>
    [HotPath]
    public int ToLocal(int serverIndex) => (uint)serverIndex < (uint)_toLocal.Length ? _toLocal[serverIndex] : -1;

    /// <summary>Converts an index of this context into the index of the same entry on the server.</summary>
    /// <param name="localIndex">A local index.</param>
    /// <returns>The index of the server, or -1 when the server has no such entry.</returns>
    [HotPath]
    public int ToServer(int localIndex) => (uint)localIndex < (uint)_toServer.Length ? _toServer[localIndex] : -1;

    /// <inheritdoc/>
    public override string ToString() => $"session table '{Name}' ({Count} entries)";

    /// <summary>Builds the table of a server: its identifiers, mapped to themselves.</summary>
    internal static SessionTable ForServer(string name, string[] identifiers)
    {
        int[] identity = new int[identifiers.Length];
        for (int i = 0; i < identity.Length; i++)
        {
            identity[i] = i;
        }

        return new SessionTable(name, identifiers, identity, identity);
    }

    /// <summary>Builds the table of a client from the identifiers of the server and its own.</summary>
    /// <param name="name">The name of the table.</param>
    /// <param name="server">The identifiers of the server.</param>
    /// <param name="local">The identifiers of the client.</param>
    /// <param name="unknown">The first identifier of the server that the client does not have, or <see langword="null"/>.</param>
    internal static SessionTable ForClient(string name, string[] server, IReadOnlyList<string> local, out string? unknown)
    {
        var byIdentifier = new Dictionary<string, int>(local.Count, StringComparer.Ordinal);
        for (int i = 0; i < local.Count; i++)
        {
            byIdentifier.TryAdd(local[i], i);
        }

        int[] toLocal = new int[server.Length];
        int[] toServer = new int[local.Count];
        Array.Fill(toServer, -1);
        unknown = null;
        for (int i = 0; i < server.Length; i++)
        {
            if (byIdentifier.TryGetValue(server[i], out int localIndex))
            {
                toLocal[i] = localIndex;
                toServer[localIndex] = i;
            }
            else
            {
                toLocal[i] = -1;
                unknown ??= server[i];
            }
        }

        return new SessionTable(name, server, toLocal, toServer);
    }

    /// <summary>Checks the identifiers a module gives for its table.</summary>
    /// <returns>A copy of the identifiers.</returns>
    /// <exception cref="InvalidOperationException">An identifier is empty, too long, or repeated, or there are too many.</exception>
    internal static string[] Snapshot(SessionTableRegistration registration)
    {
        IReadOnlyList<string> identifiers = registration.Identifiers() ?? throw new InvalidOperationException($"The session table '{registration.Name}' has no identifiers: its provider returned null.");
        if (identifiers.Count > ISessionTables.MaxEntries)
        {
            throw new InvalidOperationException($"The session table '{registration.Name}' has {identifiers.Count} entries, more than {ISessionTables.MaxEntries}.");
        }

        string[] copy = new string[identifiers.Count];
        var seen = new HashSet<string>(identifiers.Count, StringComparer.Ordinal);
        for (int i = 0; i < copy.Length; i++)
        {
            string identifier = identifiers[i];
            if (string.IsNullOrEmpty(identifier) || Encoding.UTF8.GetByteCount(identifier) > ISessionTables.MaxIdentifierBytes)
            {
                throw new InvalidOperationException($"The entry {i} of the session table '{registration.Name}' is empty or longer than {ISessionTables.MaxIdentifierBytes} bytes.");
            }

            if (!seen.Add(identifier))
            {
                throw new InvalidOperationException($"The session table '{registration.Name}' has the entry '{identifier}' twice.");
            }

            copy[i] = identifier;
        }

        return copy;
    }
}
