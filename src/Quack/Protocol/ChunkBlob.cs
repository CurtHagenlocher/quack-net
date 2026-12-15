// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Quack.Data;
using Quack.Serialization;

namespace Quack.Protocol;

// Quack v3 moves the DataChunks of FETCH_RESPONSE and SEND_DATA_REQUEST out
// of the message body. The body carries only a `chunk_count`; the chunks
// follow the body's terminator as a raw blob (DecodeQuackChunkBlob /
// QuackChunkPayloadWriter::AppendChunk in duckdb-quack v2.0-cyanoptera):
//   repeat chunk_count times:
//     object begin (no bytes) -- serializer.Begin()
//     DataChunk fields (100=rows, 101=types, 102=columns)
//     terminator 0xFFFF       -- serializer.End()
// Unlike DataChunkWrapper there is no nullable byte and no field-300 wrapper.
internal static class ChunkBlob
{
    public static IReadOnlyList<DuckDbChunk> Read(BinaryDeserializer d, ulong chunkCount)
    {
        if (chunkCount == 0)
        {
            return [];
        }
        // The count comes off the wire, so don't trust it for the allocation.
        List<DuckDbChunk> chunks = new((int)Math.Min(chunkCount, 1024));
        for (ulong i = 0; i < chunkCount; i++)
        {
            // DataChunkReader.Read consumes the object begin/terminator pair.
            chunks.Add(DataChunkReader.Read(d));
        }
        return chunks;
    }

    public static void Write(BinarySerializer s, IReadOnlyList<DuckDbChunk> chunks)
    {
        foreach (DuckDbChunk chunk in chunks)
        {
            // DataChunkWriter.Write emits the object begin/terminator pair.
            DataChunkWriter.Write(s, chunk);
        }
    }
}
