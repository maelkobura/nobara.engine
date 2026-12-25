// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Network.Voxel;

/// <summary>
/// The attachments that modules add to the chunks, on a client: those of a record
/// load as its chunk lands, and one that comes alone loads at once, or right
/// after the record that it follows.
/// </summary>
internal sealed partial class ChunkReceiver
{
    private readonly ChunkAttachmentRegistry _attachments;
    private SessionTable? _attachmentTable;
    private long _attachmentsReceived;
    private long _attachmentsRejected;

    private void OnAttachment(NetworkConnection sender, ReadOnlySpan<byte> payload)
    {
        var header = new BitReader(payload);
        var chunk = new ChunkCoordinate(header.ReadVarInt32(), header.ReadVarInt32(), header.ReadVarInt32());
        uint index = header.ReadVarUInt32();
        byte flag = header.ReadByte();
        int local = index > int.MaxValue ? -1 : _attachmentTable?.ToLocal((int)index) ?? -1;
        if (header.HasError || flag > 1 || local < 0)
        {
            _attachmentsRejected++;
            _logger.Warning("A chunk attachment from the server is refused: its header is malformed.");
            return;
        }

        _attachmentsReceived++;
        if (_terrain is not { IsDestroyed: false } terrain || !_held.TryGetValue(chunk, out HeldChunk? held) || held.Broken)
        {
            // Nowhere to load it, or the chunk was asked again: its record will carry the attachment.
            return;
        }

        ChunkAttachment attachment = _attachments.Attachments[local];
        object? content = null;
        if (flag == 1 && !ChunkAttachmentRegistry.TryRead(attachment, payload[(header.BitPosition >> 3)..], out content))
        {
            RejectAttachments(chunk, 1);
            return;
        }

        if (held.Landed)
        {
            LoadAttachment(attachment, terrain, chunk, content);
        }
        else
        {
            held.Attachments.Add((attachment, content));
        }
    }

    private void RejectAttachments(ChunkCoordinate chunk, int count)
    {
        _attachmentsRejected += count;
        _logger.Warning($"{count} attachments of the chunk ({chunk.X}, {chunk.Y}, {chunk.Z}) from the server do not read, and are left out.");
    }

    private void LoadAttachment(ChunkAttachment attachment, Grid terrain, ChunkCoordinate chunk, object? content)
    {
        if (_connection is null || !attachment.IsActive) return;
        try
        {
            attachment.Load(_connection, terrain, chunk, content);
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or EngineStopException))
        {
            attachment.Module.ReportFault(exception);
        }
    }
}
