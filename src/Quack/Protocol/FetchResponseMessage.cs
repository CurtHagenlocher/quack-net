// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Quack.Data;
using Quack.Serialization;

namespace Quack.Protocol;

// One dense batch of a result. Body fields:
//   1 chunk_count   -- idx_t, default 0
//   2 total_batches -- optional_idx, set on the terminal response only
//   3 batch_index   -- optional_idx, the batch this response carries
// followed by `chunk_count` chunks as a raw blob (see ChunkBlob). A response
// with no chunks is the terminal one; it reports the result's batch count
// (counted after the PREPARE-inline batches) so the client can check that it
// saw every batch.
public sealed record FetchResponseMessage : QuackMessage
{
    public override MessageType MessageType => MessageType.FetchResponse;

    public IReadOnlyList<DuckDbChunk> Results { get; init; } = [];
    public ulong? TotalBatches { get; init; }
    public ulong? BatchIndex { get; init; }

    public bool IsEndOfStream => Results.Count == 0;

    internal override void SerializeBody(BinarySerializer s)
    {
        s.WritePropertyWithDefault(fieldId: 1, (ulong)Results.Count);
        if (TotalBatches is not null) s.WriteProperty(fieldId: 2, OptionalIdx.Encode(TotalBatches));
        if (BatchIndex is not null) s.WriteProperty(fieldId: 3, OptionalIdx.Encode(BatchIndex));
    }

    internal override void SerializeBlob(BinarySerializer s) => ChunkBlob.Write(s, Results);

    internal static FetchResponseMessage DeserializeBody(BinaryDeserializer d, out ulong chunkCount)
    {
        chunkCount = 0;
        ulong? totalBatches = null;
        ulong? batchIndex = null;
        if (d.TryBeginProperty(fieldId: 1)) chunkCount = d.ReadUInt64();
        if (d.TryBeginProperty(fieldId: 2)) totalBatches = OptionalIdx.Decode(d.ReadUInt64());
        if (d.TryBeginProperty(fieldId: 3)) batchIndex = OptionalIdx.Decode(d.ReadUInt64());

        return new FetchResponseMessage
        {
            TotalBatches = totalBatches,
            BatchIndex = batchIndex,
        };
    }
}
