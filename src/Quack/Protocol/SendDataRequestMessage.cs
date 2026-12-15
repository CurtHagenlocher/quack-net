// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Quack.Data;
using Quack.Serialization;

namespace Quack.Protocol;

// Client -> server: one dense batch of rows for a data stream that a running
// statement drains through scan_data_from_quack_client(stream_id, ...). This
// replaces quack v1's APPEND_REQUEST (same message type number, 9). Body:
//   1 stream_id     -- string
//   2 chunk_count   -- idx_t, default 0
//   3 total_batches -- optional_idx, set on the terminal message only
//   4 batch_index   -- optional_idx, dense from 1; unset on the terminal message
// followed by `chunk_count` chunks as a raw blob (see ChunkBlob).
//
// The server reorders batches by index and drops a repeated index, so a
// retry is safe. The stream ends with a chunk-less message that carries
// total_batches; a short stream then fails the statement.
public sealed record SendDataRequestMessage : QuackMessage
{
    public override MessageType MessageType => MessageType.SendDataRequest;

    public string StreamId { get; init; } = string.Empty;
    public IReadOnlyList<DuckDbChunk> Chunks { get; init; } = [];
    public ulong? TotalBatches { get; init; }
    public ulong? BatchIndex { get; init; }

    internal override void SerializeBody(BinarySerializer s)
    {
        s.WritePropertyWithDefault(fieldId: 1, StreamId);
        s.WritePropertyWithDefault(fieldId: 2, (ulong)Chunks.Count);
        if (TotalBatches is not null) s.WriteProperty(fieldId: 3, OptionalIdx.Encode(TotalBatches));
        if (BatchIndex is not null) s.WriteProperty(fieldId: 4, OptionalIdx.Encode(BatchIndex));
    }

    internal override void SerializeBlob(BinarySerializer s) => ChunkBlob.Write(s, Chunks);

    internal static SendDataRequestMessage DeserializeBody(BinaryDeserializer d, out ulong chunkCount)
    {
        string streamId = string.Empty;
        chunkCount = 0;
        ulong? totalBatches = null;
        ulong? batchIndex = null;
        if (d.TryBeginProperty(fieldId: 1)) streamId = d.ReadString();
        if (d.TryBeginProperty(fieldId: 2)) chunkCount = d.ReadUInt64();
        if (d.TryBeginProperty(fieldId: 3)) totalBatches = OptionalIdx.Decode(d.ReadUInt64());
        if (d.TryBeginProperty(fieldId: 4)) batchIndex = OptionalIdx.Decode(d.ReadUInt64());

        return new SendDataRequestMessage
        {
            StreamId = streamId,
            TotalBatches = totalBatches,
            BatchIndex = batchIndex,
        };
    }
}
