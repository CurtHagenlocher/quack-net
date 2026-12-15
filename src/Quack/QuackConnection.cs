// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Quack.Data;
using Quack.Protocol;
using Quack.Transport;
using Quack.Types;

namespace Quack;

// A live quack-protocol session against a DuckDB server. Opening sends a
// ConnectionRequest and stashes the server-assigned session id; the id is
// echoed in every subsequent request header until DisposeAsync sends the
// DisconnectMessage.
//
// Protocol: quack version 3, as served by DuckDB 2.0 (duckdb-quack
// v2.0-cyanoptera). DuckDB 1.5 servers speak version 1 and reject this
// client at the handshake (and vice versa).
//
// Heartbeat lease: the server drops a session that sends nothing for its
// heartbeat timeout (requested at open, default 60s). The connection keeps
// the lease alive with a HeartbeatRequest every third of the timeout until
// it is disposed.
//
// Cancellation semantics: when a CancellationToken passed to any *Async
// method fires, the local HTTP request is aborted and the underlying
// transport is marked broken — subsequent *Async calls throw, and
// DisposeAsync skips its DisconnectMessage attempt (which would race with
// the mid-flight request) and just releases the socket. Callers who hit
// cancellation must dispose and reopen. To stop a running query on the
// server without losing the connection, call CancelAsync from another
// thread instead; the in-flight call then fails with a QuackException whose
// ServerExceptionType is "Interrupt".
//
// Auto-reconnect (opt-in via OpenAsync's autoReconnect parameter): when
// the server reports the connection_id is unknown or its lease expired —
// typically because the server was restarted and its in-memory session map
// is gone — the next ExecuteAsync/AppendAsync call will transparently
// re-handshake (sending a fresh ConnectionRequest with the retained token)
// and retry once. Fetching more of a result is deliberately NOT
// auto-recovered: the server's result is gone and re-executing the query
// that produced it could have side effects. Auto-reconnect silently drops
// session-level state on the server (transactions, SET, ATTACH, temp
// tables, prepared statements) — the user-visible recovery is correct only
// for stateless queries. SessionGeneration is bumped every time a
// re-handshake succeeds.
public sealed class QuackConnection : IAsyncDisposable
{
    // The quack wire-protocol version this client speaks (QUACK_VERSION in
    // duckdb-quack). The server accepts a connection only if it is inside
    // the client's [min, max] range.
    public const ulong ProtocolVersion = 3;

    public static readonly TimeSpan DefaultHeartbeatTimeout = TimeSpan.FromSeconds(60);

    // Chunks (each at most 2048 rows) per SEND_DATA batch when appending.
    private const int AppendChunksPerBatch = 16;

    private readonly QuackTransport _transport;
    private readonly bool _ownsTransport;
    private readonly string _token;
    private readonly string _clientId;
    private readonly ulong _requestedHeartbeatSeconds;
    private readonly bool _autoReconnect;
    private readonly SemaphoreSlim _reconnectLock = new(1, 1);
    private readonly CancellationTokenSource _heartbeatStop = new();
    private readonly Task _heartbeatLoop;
    private string _connectionId;
    private int _sessionGeneration;
    private int _disposed;

    public string ConnectionId => Volatile.Read(ref _connectionId)!;
    public string ServerDuckDbVersion { get; }
    public string ServerPlatform { get; }
    public ulong QuackVersion { get; }
    // The heartbeat lease the server granted.
    public TimeSpan HeartbeatTimeout { get; }
    public QuackUri ServerUri => _transport.Uri;
    public int SessionGeneration => Volatile.Read(ref _sessionGeneration);
    public bool AutoReconnect => _autoReconnect;

    internal QuackTransport Transport => _transport;

    private QuackConnection(
        QuackTransport transport,
        bool ownsTransport,
        string token,
        string clientId,
        ulong requestedHeartbeatSeconds,
        bool autoReconnect,
        ConnectionResponseMessage response)
    {
        _transport = transport;
        _ownsTransport = ownsTransport;
        _token = token;
        _clientId = clientId;
        _requestedHeartbeatSeconds = requestedHeartbeatSeconds;
        _autoReconnect = autoReconnect;
        _connectionId = response.ConnectionId;
        ServerDuckDbVersion = response.ServerDuckDbVersion;
        ServerPlatform = response.ServerPlatform;
        QuackVersion = response.QuackVersion;
        HeartbeatTimeout = TimeSpan.FromSeconds(response.HeartbeatTimeoutSeconds);
        _heartbeatLoop = Task.Run(() => HeartbeatLoopAsync(HeartbeatTimeout / 3, _heartbeatStop.Token));
    }

    public static Task<QuackConnection> OpenAsync(string quackUri, string token, CancellationToken cancellationToken = default)
        => OpenAsync(QuackUri.Parse(quackUri), token, cancellationToken: cancellationToken);

    // heartbeatTimeout: the lease to ask the server for (whole seconds, at
    // least 1s); defaults to DefaultHeartbeatTimeout.
    // clientId: an optional identity for the server's logs and
    // quack_active_connections(); the server stores only an HMAC of it.
    public static async Task<QuackConnection> OpenAsync(
        QuackUri uri,
        string token,
        HttpClient? httpClient = null,
        bool autoReconnect = false,
        TimeSpan? heartbeatTimeout = null,
        string? clientId = null,
        CancellationToken cancellationToken = default)
    {
        QuackTransport transport = new(uri, httpClient);
        try
        {
            return await OpenInternalAsync(transport, ownsTransport: true, token, autoReconnect, heartbeatTimeout, clientId, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            transport.Dispose();
            throw;
        }
    }

    public static Task<QuackConnection> OpenAsync(
        QuackTransport transport,
        string token,
        bool autoReconnect = false,
        TimeSpan? heartbeatTimeout = null,
        string? clientId = null,
        CancellationToken cancellationToken = default)
        => OpenInternalAsync(transport, ownsTransport: false, token, autoReconnect, heartbeatTimeout, clientId, cancellationToken);

    private static async Task<QuackConnection> OpenInternalAsync(
        QuackTransport transport,
        bool ownsTransport,
        string token,
        bool autoReconnect,
        TimeSpan? heartbeatTimeout,
        string? clientId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(token);

        TimeSpan timeout = heartbeatTimeout ?? DefaultHeartbeatTimeout;
        if (timeout < TimeSpan.FromSeconds(1))
        {
            throw new ArgumentOutOfRangeException(nameof(heartbeatTimeout), timeout, "The heartbeat timeout must be at least one second.");
        }
        ulong heartbeatSeconds = (ulong)timeout.TotalSeconds;
        string id = clientId ?? string.Empty;

        ConnectionResponseMessage response = await HandshakeAsync(transport, token, id, heartbeatSeconds, cancellationToken).ConfigureAwait(false);
        return new QuackConnection(transport, ownsTransport, token, id, heartbeatSeconds, autoReconnect, response);
    }

    private static async Task<ConnectionResponseMessage> HandshakeAsync(
        QuackTransport transport, string token, string clientId, ulong heartbeatSeconds, CancellationToken cancellationToken)
    {
        ConnectionRequestMessage request = new()
        {
            AuthString = token,
            ClientDuckDbVersion = ClientLibraryVersion(),
            ClientPlatform = ClientPlatformString(),
            MinSupportedQuackVersion = ProtocolVersion,
            MaxSupportedQuackVersion = ProtocolVersion,
            ClientId = clientId,
            HeartbeatTimeoutSeconds = heartbeatSeconds,
        };

        ConnectionResponseMessage response = await transport
            .SendAsync<ConnectionResponseMessage>(request, cancellationToken)
            .ConfigureAwait(false);

        if (response.QuackVersion != ProtocolVersion)
        {
            throw new QuackException(
                $"Server negotiated quack version {response.QuackVersion}, but this client only supports version {ProtocolVersion}.");
        }
        if (response.HeartbeatTimeoutSeconds == 0)
        {
            throw new QuackException("Server granted a heartbeat timeout of 0 seconds.");
        }
        return response;
    }

    public async Task<QuackQueryResult> ExecuteAsync(string sqlQuery, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(sqlQuery);

        Int128 queryUuid = NewQueryUuid();
        PrepareResponseMessage response = await SendWithReconnectAsync<PrepareResponseMessage>(
            id => new PrepareRequestMessage { ConnectionId = id, SqlQuery = sqlQuery, QueryUuid = queryUuid },
            cancellationToken).ConfigureAwait(false);

        // Snapshot ConnectionId after the (possibly retried) send so that
        // a subsequent FetchRequest carries the post-reconnect id.
        return new QuackQueryResult(
            transport: _transport,
            connectionId: ConnectionId,
            columnTypes: response.ResultTypes,
            columnNames: response.ResultNames,
            firstBatch: response.Results,
            needsMoreFetch: response.NeedsMoreFetch,
            queryUuid: response.QueryUuid);
    }

    // Interrupts the query running on this connection. Pass the QueryUuid of
    // a QuackQueryResult to cancel only that query (the server rejects a
    // mismatch), or omit it to cancel whatever is running. Call it from a
    // different thread than the one awaiting the query.
    public async Task CancelAsync(Int128 queryUuid = default, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        _ = await _transport
            .SendAsync<SuccessResponse>(new CancelRequestMessage { ConnectionId = ConnectionId, QueryUuid = queryUuid }, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<long> AppendAsync(string tableName, DuckDbChunk chunk, CancellationToken cancellationToken = default)
        => AppendAsync(schemaName: string.Empty, tableName: tableName, chunk: chunk, cancellationToken: cancellationToken);

    // Inserts the chunk's rows into (schema.)table, matching columns by
    // position, and returns the number of rows inserted. Quack v3 has no
    // append message: this runs
    //   INSERT INTO table SELECT * FROM scan_data_from_quack_client(stream, NULL::STRUCT(...))
    // and streams the rows to that statement with SendDataRequests.
    public async Task<long> AppendAsync(string schemaName, string tableName, DuckDbChunk chunk, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(schemaName);
        ArgumentException.ThrowIfNullOrEmpty(tableName);
        ArgumentNullException.ThrowIfNull(chunk);
        if (chunk.Types.Count == 0)
        {
            throw new ArgumentException("Cannot append a chunk with no columns.", nameof(chunk));
        }

        string streamId = Guid.NewGuid().ToString("N");
        string sql = BuildAppendSql(schemaName, tableName, streamId, chunk.Types);
        Int128 queryUuid = NewQueryUuid();

        // inline_rows = 0: the statement waits for our batches and has no
        // row to answer PREPARE with. Its scan registers the stream while it
        // binds, so PREPARE must return before the first batch is sent.
        _ = await SendWithReconnectAsync<PrepareResponseMessage>(
            id => new PrepareRequestMessage { ConnectionId = id, SqlQuery = sql, QueryUuid = queryUuid, InlineRows = 0 },
            cancellationToken).ConfigureAwait(false);
        string connectionId = ConnectionId;

        bool finished = false;
        try
        {
            ulong batchIndex = 0;
            foreach (DuckDbChunk[] batch in DataChunkSlicer.Split(chunk).Chunk(AppendChunksPerBatch))
            {
                batchIndex++;
                _ = await _transport.SendAsync<SendDataResponseMessage>(
                    new SendDataRequestMessage
                    {
                        ConnectionId = connectionId,
                        StreamId = streamId,
                        BatchIndex = batchIndex,
                        Chunks = batch,
                    },
                    cancellationToken).ConfigureAwait(false);
            }

            // The terminal message closes the stream against the batch count,
            // so a lost batch fails the statement instead of inserting less.
            _ = await _transport.SendAsync<SendDataResponseMessage>(
                new SendDataRequestMessage { ConnectionId = connectionId, StreamId = streamId, TotalBatches = batchIndex },
                cancellationToken).ConfigureAwait(false);

            // The statement's result is one row: the number of rows inserted.
            // Fetching it also surfaces a failure after the last batch (e.g. a
            // constraint violation).
            FetchResponseMessage result = await _transport.SendAsync<FetchResponseMessage>(
                new FetchRequestMessage { ConnectionId = connectionId, QueryUuid = queryUuid, BatchIndex = 1 },
                cancellationToken).ConfigureAwait(false);
            finished = true;
            return ReadInsertedRowCount(result);
        }
        finally
        {
            if (!finished && !_transport.IsBroken)
            {
                // Otherwise the server statement waits for batches until the
                // connection's next query displaces it.
                try
                {
                    await _transport
                        .SendAsync<SuccessResponse>(new CancelRequestMessage { ConnectionId = connectionId, QueryUuid = queryUuid }, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch
                {
                    // Best effort; don't mask the original failure.
                }
            }
        }
    }

    private static string BuildAppendSql(string schemaName, string tableName, string streamId, IReadOnlyList<LogicalType> types)
    {
        StringBuilder sql = new("INSERT INTO ");
        if (schemaName.Length > 0)
        {
            sql.Append(LogicalTypeSql.QuoteIdentifier(schemaName)).Append('.');
        }
        sql.Append(LogicalTypeSql.QuoteIdentifier(tableName));
        // The prototype's type, not its value, tells the scan the stream's
        // schema, so the statement can be planned before any data arrives.
        // Field names are irrelevant: SELECT * inserts by position.
        sql.Append(" SELECT * FROM scan_data_from_quack_client(")
            .Append(LogicalTypeSql.QuoteLiteral(streamId))
            .Append(", NULL::STRUCT(");
        for (int i = 0; i < types.Count; i++)
        {
            if (i > 0) sql.Append(", ");
            sql.Append(CultureInfo.InvariantCulture, $"\"c{i}\" ").Append(LogicalTypeSql.ToSql(types[i]));
        }
        sql.Append("))");
        return sql.ToString();
    }

    private static long ReadInsertedRowCount(FetchResponseMessage result)
    {
        foreach (DuckDbChunk chunk in result.Results)
        {
            if (chunk.RowCount > 0 && chunk.Columns.Count > 0
                && chunk.Columns[0] is FixedSizeColumn { ElementSize: 8 } count
                && !count.IsNull(0))
            {
                return BitConverter.ToInt64(count.GetBytes(0));
            }
        }
        return -1;
    }

    // Sends a message that carries a connection_id (Prepare). If the
    // server reports the session is gone AND auto-reconnect is enabled,
    // re-handshakes once and retries the request with the new id. The lock
    // serialises concurrent reconnect attempts and the SessionGeneration
    // check lets racing callers piggy-back on a peer's reconnect instead of
    // re-doing it.
    private async Task<TResponse> SendWithReconnectAsync<TResponse>(
        Func<string, QuackMessage> buildRequest,
        CancellationToken cancellationToken)
        where TResponse : QuackMessage
    {
        string idAtSend = ConnectionId;
        int genAtSend = SessionGeneration;
        try
        {
            return await _transport.SendAsync<TResponse>(buildRequest(idAtSend), cancellationToken).ConfigureAwait(false);
        }
        catch (QuackSessionExpiredException) when (_autoReconnect)
        {
            await EnsureReconnectedAsync(genAtSend, cancellationToken).ConfigureAwait(false);
            // Second attempt uses the post-reconnect id. If it fails, throw —
            // we don't loop, to avoid masking a genuine ongoing problem.
            return await _transport.SendAsync<TResponse>(buildRequest(ConnectionId), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task EnsureReconnectedAsync(int generationAtFailure, CancellationToken cancellationToken)
    {
        await _reconnectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another caller already reconnected for us.
            if (SessionGeneration != generationAtFailure)
            {
                return;
            }
            ConnectionResponseMessage response = await HandshakeAsync(_transport, _token, _clientId, _requestedHeartbeatSeconds, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _connectionId, response.ConnectionId);
            Interlocked.Increment(ref _sessionGeneration);
        }
        finally
        {
            _reconnectLock.Release();
        }
    }

    // Renews the server-side lease until the connection is disposed. Failures
    // are swallowed: a lost session shows up (and, with auto-reconnect, is
    // recovered) on the caller's next request.
    private async Task HeartbeatLoopAsync(TimeSpan interval, CancellationToken stop)
    {
        try
        {
            using PeriodicTimer timer = new(interval);
            while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
            {
                if (_transport.IsBroken)
                {
                    return;
                }
                try
                {
                    // Not cancelled by `stop`: a cancelled request would mark
                    // the shared transport broken. DisposeAsync waits for it.
                    _ = await _transport
                        .SendAsync<SuccessResponse>(new HeartbeatRequestMessage { ConnectionId = ConnectionId }, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (QuackException)
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        await _heartbeatStop.CancelAsync().ConfigureAwait(false);
        try
        {
            // Bounded: a heartbeat stuck on a dead server must not hang Dispose.
            await _heartbeatLoop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        if (!_transport.IsBroken)
        {
            try
            {
                await _transport
                    .SendAsync<SuccessResponse>(new DisconnectMessage { ConnectionId = ConnectionId }, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Best-effort: the server may already have gone away. Don't mask
                // the original (probably more interesting) reason for disposing.
            }
        }
        if (_ownsTransport)
        {
            _transport.Dispose();
        }
        _heartbeatStop.Dispose();
        _reconnectLock.Dispose();
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(QuackConnection));
        }
    }

    // A random, non-zero query id. The server treats 0 as its own internal
    // traffic (and, for CANCEL, as a wildcard).
    internal static Int128 NewQueryUuid()
    {
        Span<byte> bytes = stackalloc byte[16];
        Int128 value;
        do
        {
            RandomNumberGenerator.Fill(bytes);
            value = new Int128(BitConverter.ToUInt64(bytes[..8]), BitConverter.ToUInt64(bytes[8..]));
        }
        while (value == Int128.Zero);
        return value;
    }

    private static string ClientLibraryVersion()
    {
        Version? version = typeof(QuackConnection).Assembly.GetName().Version;
        return version is null ? "quack-net" : $"quack-net {version.ToString(3)}";
    }

    private static string ClientPlatformString()
    {
        string os = RuntimeInformation.OSDescription;
        string arch = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        return $".NET {Environment.Version.ToString(3)} on {os} ({arch})";
    }
}
