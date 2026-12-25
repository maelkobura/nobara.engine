// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Network.Entities;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The attachments that modules add to the chunks, on a server: the records carry
/// them, and an attachment that changes alone goes to the clients that hold its
/// chunk, at the end of the tick, after the differences.
/// </summary>
internal sealed partial class ChunkStreamer
{
    private readonly ChunkAttachmentRegistry _attachments;
    private readonly HashSet<ChangedAttachment> _changedAttachments = [];
    private readonly byte[] _attachmentMessage = new byte[ChunkWire.MaxAttachmentMessage];

    /// <summary>Takes the change of an attachment: the record of its chunk in the cache is obsolete, and the clients that hold the chunk need the attachment.</summary>
    internal void OnAttachmentChanged(ChunkAttachment attachment, Grid terrain, ChunkCoordinate chunk)
    {
        if (_cache.TryGetValue(new CacheKey(terrain, chunk), out CacheEntry? entry)) entry.IsReady = false;
        if (IsHeld(terrain, chunk)) _changedAttachments.Add(new ChangedAttachment(attachment, terrain, chunk));
    }

    [HotPath]
    private void SendAttachments()
    {
        if (_changedAttachments.Count == 0) return;
        foreach (ChangedAttachment changed in _changedAttachments) SendAttachment(changed);
        _changedAttachments.Clear();
    }

    [HotPath]
    private void SendAttachment(in ChangedAttachment changed)
    {
        (ChunkAttachment attachment, Grid terrain, ChunkCoordinate chunk) = changed;
        if (terrain.IsDestroyed || !attachment.IsActive) return;
        var header = new BitWriter(_attachmentMessage);
        header.WriteVarInt32(chunk.X);
        header.WriteVarInt32(chunk.Y);
        header.WriteVarInt32(chunk.Z);
        header.WriteVarUInt32((uint)IndexOf(attachment));
        int flag = header.BytesWritten;
        bool hasContent = ChunkAttachmentRegistry.TryWrite(attachment, terrain, chunk, _attachmentMessage.AsSpan(flag + 1, INetworkChunks.MaxAttachmentSize), out int length, out Exception? exception);
        if (exception is not null)
        {
            Report(attachment, exception);
            return;
        }

        _attachmentMessage[flag] = hasContent ? (byte)1 : (byte)0;
        ReadOnlySpan<byte> message = _attachmentMessage.AsSpan(0, flag + 1 + length);
        var cell = new AreaCell(chunk.X, chunk.Y, chunk.Z);
        for (int i = 0; i < _ordered.Count; i++)
        {
            ClientStream stream = _ordered[i];
            if (!ReferenceEquals(stream.Terrain, terrain) || !stream.Sent.ContainsKey(cell)) continue;
            _network.Send(stream.Area.Connection, _wire.Attachment, message);
            stream.Tokens -= message.Length;
            stream.AttachmentsSent++;
            stream.AttachmentBytes += message.Length;
        }
    }

    [HotPath]
    private int IndexOf(ChunkAttachment attachment)
    {
        for (int i = 0; i < _attachments.Attachments.Count; i++)
        {
            if (ReferenceEquals(_attachments.Attachments[i], attachment)) return i;
        }

        return -1;
    }

    private void ForgetAttachments(Grid terrain, ChunkCoordinate chunk)
    {
        for (int i = 0; i < _attachments.Attachments.Count; i++)
        {
            _attachments.Attachments[i].Forget(terrain, chunk);
            _changedAttachments.Remove(new ChangedAttachment(_attachments.Attachments[i], terrain, chunk));
        }
    }

    private void ClearAttachments()
    {
        foreach (ChunkAttachment attachment in _attachments.Attachments) attachment.Clear();
        _changedAttachments.Clear();
    }

    [AllocatingWork("Only an attachment that its module could not write is reported.")]
    private static void Report(List<(ChunkAttachment Attachment, Exception Exception)> faults)
    {
        (ChunkAttachment Attachment, Exception Exception)[] reported = [.. faults];
        faults.Clear();
        foreach ((ChunkAttachment attachment, Exception exception) in reported) Report(attachment, exception);
    }

    [AllocatingWork("Only an attachment that its module could not write is reported.")]
    private static void Report(ChunkAttachment attachment, Exception exception) =>
        attachment.Module.ReportFault(new InvalidOperationException($"The chunk attachment '{attachment.Name}' could not be written: {exception.Message}", exception));

    /// <summary>An attachment that changed in a chunk that a client holds.</summary>
    [HotPath]
    private readonly record struct ChangedAttachment(ChunkAttachment Attachment, Grid Terrain, ChunkCoordinate Chunk);
}
