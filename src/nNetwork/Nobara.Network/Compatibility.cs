// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;
using System.Text;
using Nobara.Core;
using Nobara.Core.Resources;

namespace Nobara.Network;

/// <summary>A module as the handshake compares it: identifier, version, sides, and the fingerprint of the resources it defines.</summary>
internal sealed record ModuleFingerprint(string Id, string Version, Side Side, byte[] Content);

/// <summary>A resource as the handshake compares it when the content of a module differs: its identifier and the start of its hash.</summary>
internal readonly record struct ResourceFingerprint(string ObjectId, ulong Hash);

/// <summary>A refusal that one side decided, before it is sent.</summary>
internal readonly record struct Refusal(RefusalReason Reason, string Subject, string Message);

/// <summary>Compares the modules and the resources of a client and of a server.</summary>
internal static class Compatibility
{
    /// <summary>The most modules a manifest may list.</summary>
    public const int MaxModules = 1024;

    /// <summary>The most resources a client may list for one module.</summary>
    public const int MaxResources = 1 << 18;

    /// <summary>Describes the modules of a context.</summary>
    public static List<ModuleFingerprint> Describe(ModuleContext context)
    {
        IReadOnlyList<ResourceContentHash> hashes = context.Resources.GetContentHashes();
        var digests = new Dictionary<string, IncrementalHash>(StringComparer.Ordinal);
        try
        {
            Span<byte> separator = [0];
            foreach (ResourceContentHash resource in hashes)
            {
                if (!digests.TryGetValue(resource.ModuleId, out IncrementalHash? digest))
                {
                    digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    digests.Add(resource.ModuleId, digest);
                }

                digest.AppendData(Encoding.UTF8.GetBytes(resource.ObjectId));
                digest.AppendData(separator);
                digest.AppendData(resource.Hash.Span);
            }

            var modules = new List<ModuleFingerprint>(context.ContextModules.Count);
            foreach (ModuleInfo module in context.ContextModules)
            {
                byte[] content = digests.TryGetValue(module.Id, out IncrementalHash? digest) ? digest.GetHashAndReset() : SHA256.HashData([]);
                modules.Add(new ModuleFingerprint(module.Id, module.Version, module.Side, content));
            }

            return modules;
        }
        finally
        {
            foreach (IncrementalHash digest in digests.Values)
            {
                digest.Dispose();
            }
        }
    }

    /// <summary>Lists the resources a module defines, for a comparison resource by resource.</summary>
    public static List<ResourceFingerprint> ListResources(ModuleContext context, string moduleId)
    {
        var resources = new List<ResourceFingerprint>();
        foreach (ResourceContentHash resource in context.Resources.GetContentHashes())
        {
            if (resource.ModuleId == moduleId)
            {
                resources.Add(new ResourceFingerprint(resource.ObjectId, Start(resource.Hash.Span)));
            }
        }

        return resources;
    }

    /// <summary>Compares the modules of a server with those of a client.</summary>
    /// <param name="server">The modules of the server.</param>
    /// <param name="client">The modules of the client.</param>
    /// <param name="differentContent">The first common module whose resources differ, when nothing else does.</param>
    /// <returns>A refusal for a missing module or a different version; <see langword="null"/> otherwise.</returns>
    public static Refusal? Compare(IReadOnlyList<ModuleFingerprint> server, IReadOnlyList<ModuleFingerprint> client, out string? differentContent)
    {
        differentContent = null;
        var serverById = server.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var clientById = new Dictionary<string, ModuleFingerprint>(StringComparer.Ordinal);
        foreach (ModuleFingerprint module in client)
        {
            clientById.TryAdd(module.Id, module);
        }

        foreach (ModuleFingerprint remote in client)
        {
            if (!serverById.TryGetValue(remote.Id, out ModuleFingerprint? local))
            {
                if ((remote.Side & Side.Server) == 0)
                {
                    continue;
                }

                return new Refusal(RefusalReason.ModuleMissing, remote.Id, $"The module '{remote.Id}' {remote.Version} of the client is not on the server.");
            }

            // A module on both sides is compared whatever side the client claims for it.
            if (local.Version != remote.Version)
            {
                return new Refusal(RefusalReason.ModuleVersionMismatch, remote.Id, $"The module '{remote.Id}' is {local.Version} on the server and {remote.Version} on the client.");
            }
        }

        foreach (ModuleFingerprint local in server)
        {
            if ((local.Side & Side.Client) != 0 && !clientById.ContainsKey(local.Id))
            {
                return new Refusal(RefusalReason.ModuleMissing, local.Id, $"The module '{local.Id}' {local.Version} of the server is not on the client.");
            }
        }

        foreach (ModuleFingerprint local in server)
        {
            if (local.Side == Side.Both
                && clientById.TryGetValue(local.Id, out ModuleFingerprint? remote)
                && !local.Content.AsSpan().SequenceEqual(remote.Content))
            {
                differentContent = local.Id;
                break;
            }
        }

        return null;
    }

    /// <summary>Names the first resource that differs between the lists of a module.</summary>
    public static Refusal CompareResources(string moduleId, IReadOnlyList<ResourceFingerprint> server, IReadOnlyList<ResourceFingerprint> client)
    {
        var clientById = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (ResourceFingerprint resource in client)
        {
            clientById.TryAdd(resource.ObjectId, resource.Hash);
        }

        var serverIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (ResourceFingerprint resource in server)
        {
            serverIds.Add(resource.ObjectId);
            if (!clientById.TryGetValue(resource.ObjectId, out ulong hash))
            {
                return Different(resource.ObjectId, $"The resource '{resource.ObjectId}' of the module '{moduleId}' is on the server but not on the client.");
            }

            if (hash != resource.Hash)
            {
                return Different(resource.ObjectId, $"The resource '{resource.ObjectId}' of the module '{moduleId}' differs between the server and the client.");
            }
        }

        foreach (ResourceFingerprint resource in client)
        {
            if (!serverIds.Contains(resource.ObjectId))
            {
                return Different(resource.ObjectId, $"The resource '{resource.ObjectId}' of the module '{moduleId}' is on the client but not on the server.");
            }
        }

        // Same resources and hashes, in another order: the fingerprints still differ.
        return new Refusal(RefusalReason.ContentMismatch, moduleId, $"The resources of the module '{moduleId}' differ between the server and the client.");
    }

    private static Refusal Different(string objectId, string message) =>
        new(RefusalReason.ContentMismatch, objectId, message);

    private static ulong Start(ReadOnlySpan<byte> hash) =>
        hash.Length >= 8 ? System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(hash) : 0;
}
