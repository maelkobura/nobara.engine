// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Google.Protobuf;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Network;
using Nobara.Voxel;
using Nobara.World.Schemas;

namespace Nobara.World;

/// <summary>
/// The export of a template from the game: a client sends the two corners, and
/// a server in development mode writes the file on its own disk, because it
/// alone has the whole data of the blocks.
/// </summary>
[UsesOptionalDependency(NetworkModuleId)]
internal sealed class TemplateExportLink : IDisposable
{
    /// <summary>The identifier of nNetwork.</summary>
    public const string NetworkModuleId = "nobara.network";

    private const string AskName = "world.export";
    private const string ReplyName = "world.exported";
    private const int MaximumRequest = 1024;
    private const int MaximumReply = 16 * 1024;
    private const int MaximumText = 512;

    private readonly INetwork _network;
    private readonly ByteMessageType _ask;
    private readonly ByteMessageType _reply;
    private readonly NetworkSubscription _subscription;

    private TemplateExportLink(ModuleContext context, INetwork network, IStructures? structures)
    {
        // Both sides declare the messages whatever their mode: their tables must agree.
        _network = network;
        _ask = network.DeclareBytes(AskName, NetworkChannel.Messages, MessageDirection.ClientToServer, MaximumRequest, new MessageRate(2, 2));
        _reply = network.DeclareBytes(ReplyName, NetworkChannel.Messages, MessageDirection.ServerToClient, MaximumReply);
        if (structures is null)
        {
            _subscription = network.Subscribe(context, _reply, (_, payload) => Last = TryRead(TemplateExportReply.Parser, payload) ?? Last);
            return;
        }

        LoopAccess access = context.Jobs.DeclareLoopAccess("export of a structure template", [context.Resolve<IVoxelWorlds>().ChunkAccess], []);
        _subscription = network.Subscribe(context, _ask, (sender, payload) =>
        {
            if (!context.DevelopmentMode || TryRead(TemplateExportRequest.Parser, payload) is not { } request) return;
            using LoopAccessScope scope = access.Enter();
            TemplateExportReply reply = network.Areas.TryGet(sender, out InterestArea? area)
                ? Export(context, structures, area.Dimension, request)
                : new TemplateExportReply { Problems = { "The server does not know in which dimension the player is." } };
            network.Send(sender, _reply, reply.ToByteArray());
        });
    }

    /// <summary>Gets the last answer of the server, or <see langword="null"/> since the last request.</summary>
    public TemplateExportReply? Last { get; private set; }

    /// <summary>Declares the messages. Call it during initialization, only when nNetwork is active.</summary>
    /// <param name="context">The context of nWorld.</param>
    /// <param name="structures">What makes the templates, on a server; <see langword="null"/> on a client.</param>
    /// <returns>The link, or <see langword="null"/> without the service of nNetwork.</returns>
    public static TemplateExportLink? Create(ModuleContext context, IStructures? structures) =>
        context.TryResolve(out INetwork? network) ? new TemplateExportLink(context, network, structures) : null;

    /// <summary>Asks the server for a file, which it writes some ticks later.</summary>
    /// <returns><see langword="false"/> when the request cannot be sent: no server, or a name that is too long.</returns>
    public bool Ask(TemplateExportRequest request)
    {
        Last = null;
        byte[] payload = request.ToByteArray();
        return payload.Length <= MaximumRequest && _network.Connections is [{ State: ConnectionState.Connected } server, ..] && _network.Send(server, _ask, payload);
    }

    /// <summary>Stops listening to the messages.</summary>
    public void Dispose() => _subscription.Dispose();

    // The name comes from a client: letters, digits, '_', and '-' only, so that it never leaves the folder.
    private static bool IsFileName(string name) => name.Length is > 0 and <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static TemplateExportReply Export(ModuleContext context, IStructures structures, DimensionId dimension, TemplateExportRequest request)
    {
        var reply = new TemplateExportReply();
        if (!IsFileName(request.Name))
        {
            reply.Problems.Add("The name of the file has 1 to 64 letters, digits, '_', or '-'.");
            return reply;
        }

        if (!context.Resolve<IVoxelWorlds>().TryGetTerrain(dimension, out _))
        {
            reply.Problems.Add($"The {dimension} has no terrain.");
            return reply;
        }

        StructureExport export = structures.Export(
            dimension,
            new BlockCoordinate(request.FirstX, request.FirstY, request.FirstZ),
            new BlockCoordinate(request.SecondX, request.SecondY, request.SecondZ),
            request.Unchanged.Length > 0 ? request.Unchanged : null);
        reply.Problems.Add(export.Problems.Take(8).Select(Shorten));
        reply.Warnings.Add(export.Warnings.Take(8).Select(Shorten));
        if (export.File is not { } file) return reply;
        string path = Path.Combine(context.Paths.Root, "exports", "structures", request.Name + ".nbst");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, file);
            reply.Path = path;
            context.Logger.Info($"Exported a structure template to '{path}'.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            reply.Problems.Add(Shorten($"The file cannot be written: {exception.Message}"));
        }

        return reply;
    }

    private static string Shorten(string text) => text.Length <= MaximumText ? text : text[..MaximumText] + "…";

    private static T? TryRead<T>(MessageParser<T> parser, ReadOnlySpan<byte> payload)
        where T : class, IMessage<T>
    {
        try
        {
            return parser.ParseFrom(payload);
        }
        catch (InvalidProtocolBufferException)
        {
            return null;
        }
    }
}
