// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Runtime.CompilerServices;
using Quack.Data;
using Quack.Protocol;
using Quack.Transport;
using Quack.Types;

namespace Quack;

// Streaming result for a prepared SQL query. The first batch of chunks arrives
// with the PrepareResponse; subsequent batches are pulled via FetchRequest.
//
// Quack v3 numbers the fetched batches densely from 1 (after the ones the
// PREPARE response carried). Each FetchRequest names the batch it wants and
// acknowledges the ones before it, so the server can free them. The stream
// ends with a FetchResponse that carries no chunks and reports the batch
// count, which we check against what we received.
//
// Cancelling the token passed to GetChunksAsync/ToListAsync aborts the local
// HTTP wait for the next batch but does not interrupt server-side execution;
// use QuackConnection.CancelAsync(QueryUuid) for that.
public sealed class QuackQueryResult
{
    private readonly QuackTransport _transport;
    private readonly string _connectionId;
    private readonly IReadOnlyList<DuckDbChunk> _firstBatch;
    private readonly bool _needsMoreFetch;
    private readonly Int128 _queryUuid;

    public IReadOnlyList<LogicalType> ColumnTypes { get; }
    public IReadOnlyList<string> ColumnNames { get; }

    // The client-chosen id the query ran under; pass it to
    // QuackConnection.CancelAsync to interrupt this query.
    public Int128 QueryUuid => _queryUuid;

    [Obsolete("Renamed to QueryUuid in quack protocol v3.")]
    public Int128 ResultUuid => _queryUuid;

    internal QuackQueryResult(
        QuackTransport transport,
        string connectionId,
        IReadOnlyList<LogicalType> columnTypes,
        IReadOnlyList<string> columnNames,
        IReadOnlyList<DuckDbChunk> firstBatch,
        bool needsMoreFetch,
        Int128 queryUuid)
    {
        _transport = transport;
        _connectionId = connectionId;
        ColumnTypes = columnTypes;
        ColumnNames = columnNames;
        _firstBatch = firstBatch;
        _needsMoreFetch = needsMoreFetch;
        _queryUuid = queryUuid;
    }

    public async IAsyncEnumerable<DuckDbChunk> GetChunksAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (DuckDbChunk chunk in _firstBatch)
        {
            yield return chunk;
        }

        if (!_needsMoreFetch)
        {
            yield break;
        }

        ulong nextBatch = 1;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            FetchResponseMessage response = await _transport.SendAsync<FetchResponseMessage>(
                new FetchRequestMessage
                {
                    ConnectionId = _connectionId,
                    QueryUuid = _queryUuid,
                    BatchIndex = nextBatch,
                    AckIndex = nextBatch - 1,
                },
                cancellationToken).ConfigureAwait(false);

            if (response.IsEndOfStream)
            {
                ulong received = nextBatch - 1;
                if (response.TotalBatches is ulong total && total != received)
                {
                    throw new QuackException(
                        $"Quack server reports {total} result batches, but the client received {received}.");
                }
                yield break;
            }

            if (response.BatchIndex is ulong index && index != nextBatch)
            {
                throw new QuackException(
                    $"Asked the quack server for result batch {nextBatch} but it sent batch {index}.");
            }
            nextBatch++;

            foreach (DuckDbChunk chunk in response.Results)
            {
                yield return chunk;
            }
        }
    }

    public async Task<IReadOnlyList<DuckDbChunk>> ToListAsync(CancellationToken cancellationToken = default)
    {
        List<DuckDbChunk> chunks = [];
        await foreach (DuckDbChunk chunk in GetChunksAsync(cancellationToken).ConfigureAwait(false))
        {
            chunks.Add(chunk);
        }
        return chunks;
    }
}
