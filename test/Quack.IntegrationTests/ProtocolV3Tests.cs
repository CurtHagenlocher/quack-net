// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Buffers.Binary;
using Quack;
using Quack.Data;
using Quack.Transport;
using Quack.Types;

namespace Quack.IntegrationTests;

// Behaviour that is new with quack protocol v3 (DuckDB 2.0).
public class ProtocolV3Tests : IClassFixture<QuackServerFixture>
{
    private readonly QuackServerFixture _server;

    public ProtocolV3Tests(QuackServerFixture server) => _server = server;

    [Fact]
    public async Task LargeResult_IsFetchedInDenseBatches()
    {
        // Well past quack_prepare_inline_rows (24576), so most rows come
        // through FETCH with batch_index/ack_index bookkeeping.
        const long rows = 300_000;
        await using QuackConnection conn = await QuackConnection.OpenAsync(_server.QuackUri, _server.Token);

        QuackQueryResult result = await conn.ExecuteAsync($"SELECT range AS i FROM range({rows})");

        long count = 0;
        long sum = 0;
        await foreach (DuckDbChunk chunk in result.GetChunksAsync())
        {
            FixedSizeColumn col = Assert.IsType<FixedSizeColumn>(chunk.Columns[0]);
            for (int i = 0; i < chunk.RowCount; i++)
            {
                sum += BinaryPrimitives.ReadInt64LittleEndian(col.GetBytes(i));
            }
            count += chunk.RowCount;
        }
        Assert.Equal(rows, count);
        Assert.Equal(rows * (rows - 1) / 2, sum);
    }

    [Fact]
    public async Task Append_MoreThanOneVector_IsSplitAndCounted()
    {
        const int rows = 50_000; // > 2048 rows, and > 16 vectors, so several SEND_DATA batches
        await using QuackConnection conn = await QuackConnection.OpenAsync(_server.QuackUri, _server.Token);
        string table = "t_v3_append_" + Guid.NewGuid().ToString("N");
        await Drain(await conn.ExecuteAsync($"CREATE TABLE {table} (id INTEGER, name VARCHAR)"));

        int[] ids = Enumerable.Range(0, rows).ToArray();
        byte[] data = new byte[rows * 4];
        for (int i = 0; i < rows; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(i * 4, 4), ids[i]);
        }
        LogicalType intType = new(LogicalTypeId.Integer);
        LogicalType varchar = new(LogicalTypeId.Varchar);
        DuckDbChunk chunk = new()
        {
            Types = [intType, varchar],
            RowCount = rows,
            Columns =
            [
                new FixedSizeColumn { Type = intType, Count = rows, Data = data, ElementSize = 4 },
                new VarBytesColumn
                {
                    Type = varchar,
                    Count = rows,
                    Values = ids.Select(i => (ReadOnlyMemory<byte>?)System.Text.Encoding.UTF8.GetBytes("n" + i)).ToArray(),
                },
            ],
        };

        long inserted = await conn.AppendAsync(table, chunk);
        Assert.Equal(rows, inserted);

        IReadOnlyList<DuckDbChunk> check = await (await conn.ExecuteAsync(
            $"SELECT count(*), sum(id), count(DISTINCT name), max(name = 'n' || id::VARCHAR) FROM {table}")).ToListAsync();
        DuckDbChunk row = Assert.Single(check);
        Assert.Equal(rows, BinaryPrimitives.ReadInt64LittleEndian(((FixedSizeColumn)row.Columns[0]).GetBytes(0)));
        Assert.Equal((long)rows * (rows - 1) / 2, (long)BinaryPrimitives.ReadInt128LittleEndian(((FixedSizeColumn)row.Columns[1]).GetBytes(0)));
        Assert.Equal(rows, BinaryPrimitives.ReadInt64LittleEndian(((FixedSizeColumn)row.Columns[2]).GetBytes(0)));
        Assert.Equal(1, ((FixedSizeColumn)row.Columns[3]).GetBytes(0)[0]);
    }

    [Fact]
    public async Task CancelAsync_InterruptsRunningQuery_AndConnectionStaysUsable()
    {
        await using QuackConnection conn = await QuackConnection.OpenAsync(_server.QuackUri, _server.Token);

        // A single aggregate row, so PREPARE waits for the whole scan.
        Task<QuackQueryResult> longQuery = conn.ExecuteAsync("SELECT count(*) FROM range(1000000000000) t1");
        await Task.Delay(500);
        await conn.CancelAsync();

        QuackException ex = await Assert.ThrowsAnyAsync<QuackException>(() => longQuery);
        Assert.Contains("Interrupt", ex.Message + ex.ServerExceptionType, StringComparison.OrdinalIgnoreCase);

        IReadOnlyList<DuckDbChunk> after = await (await conn.ExecuteAsync("SELECT 1")).ToListAsync();
        Assert.Equal(1, Assert.Single(after).RowCount);
    }

    [Fact]
    public async Task Heartbeat_KeepsIdleSessionAlive()
    {
        await using QuackConnection conn = await QuackConnection.OpenAsync(
            QuackUri.Parse(_server.QuackUri), _server.Token, heartbeatTimeout: TimeSpan.FromSeconds(2));
        Assert.Equal(TimeSpan.FromSeconds(2), conn.HeartbeatTimeout);

        // Idle for well over the lease; only heartbeats renew it.
        await Task.Delay(TimeSpan.FromSeconds(5));

        IReadOnlyList<DuckDbChunk> chunks = await (await conn.ExecuteAsync("SELECT 1")).ToListAsync();
        Assert.Equal(1, Assert.Single(chunks).RowCount);
    }

    [Fact]
    public async Task ServerError_CarriesExceptionType()
    {
        await using QuackConnection conn = await QuackConnection.OpenAsync(_server.QuackUri, _server.Token);

        QuackException ex = await Assert.ThrowsAsync<QuackException>(
            () => conn.ExecuteAsync("SELECT * FROM table_that_does_not_exist_" + Guid.NewGuid().ToString("N")));

        Assert.Equal("Catalog", ex.ServerExceptionType, ignoreCase: true);
        Assert.False(ex.ServerMustInvalidate);
    }

    private static async Task Drain(QuackQueryResult result) => await result.ToListAsync();
}
