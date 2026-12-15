// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Buffers;
using System.Buffers.Binary;
using Quack.Data;
using Quack.Protocol;
using Quack.Serialization;
using Quack.Tests.Data;
using Quack.Types;

namespace Quack.Tests.Protocol;

public class QuackMessageTests
{
    [Fact]
    public void ConnectionRequest_RoundTrips()
    {
        ConnectionRequestMessage original = new()
        {
            AuthString = "supersecret",
            ClientDuckDbVersion = "v1.5.2",
            ClientPlatform = "windows_amd64",
            MinSupportedQuackVersion = 3,
            MaxSupportedQuackVersion = 3,
            ClientId = "my-client",
            HeartbeatTimeoutSeconds = 60,
        };

        byte[] bytes = original.ToBytes();
        QuackMessage parsed = QuackMessage.Deserialize(bytes);

        ConnectionRequestMessage round = Assert.IsType<ConnectionRequestMessage>(parsed);
        Assert.Equal(MessageType.ConnectionRequest, round.MessageType);
        Assert.Equal(original.AuthString, round.AuthString);
        Assert.Equal(original.ClientDuckDbVersion, round.ClientDuckDbVersion);
        Assert.Equal(original.ClientPlatform, round.ClientPlatform);
        Assert.Equal(3UL, round.MinSupportedQuackVersion);
        Assert.Equal(3UL, round.MaxSupportedQuackVersion);
        Assert.Equal("my-client", round.ClientId);
        Assert.Equal(60UL, round.HeartbeatTimeoutSeconds);
    }

    [Fact]
    public void ConnectionRequest_EmptyConnectionId_OmittedFromHeader()
    {
        ConnectionRequestMessage msg = new() { AuthString = "tok" };
        byte[] bytes = msg.ToBytes();
        // Cheap structural check: the wire should contain the auth-string bytes
        // and not an empty connection-id field (the header omits field 2 when empty).
        Assert.Contains((byte)'t', bytes);
        QuackMessage parsed = QuackMessage.Deserialize(bytes);
        Assert.Equal(string.Empty, parsed.ConnectionId);
    }

    [Fact]
    public void Header_CarriesConnectionIdAndClientQueryId()
    {
        DisconnectMessage msg = new() { ConnectionId = "abcd1234", ClientQueryId = 17UL };
        byte[] bytes = msg.ToBytes();

        QuackMessage parsed = QuackMessage.Deserialize(bytes);
        Assert.IsType<DisconnectMessage>(parsed);
        Assert.Equal("abcd1234", parsed.ConnectionId);
        Assert.Equal(17UL, parsed.ClientQueryId);
    }

    [Fact]
    public void FetchRequest_RoundTrips()
    {
        Int128 uuid = ((Int128)0x0123456789ABCDEFL << 64) | 0xFEDCBA9876543210UL;
        FetchRequestMessage msg = new() { ConnectionId = "session", QueryUuid = uuid, BatchIndex = 4, AckIndex = 3 };

        FetchRequestMessage parsed = Assert.IsType<FetchRequestMessage>(QuackMessage.Deserialize(msg.ToBytes()));
        Assert.Equal(uuid, parsed.QueryUuid);
        Assert.Equal(4UL, parsed.BatchIndex);
        Assert.Equal(3UL, parsed.AckIndex);
    }

    [Fact]
    public void Prepare_Request_RoundTrips()
    {
        PrepareRequestMessage msg = new() { ConnectionId = "abc", SqlQuery = "SELECT 1", QueryUuid = 42 };
        PrepareRequestMessage parsed = Assert.IsType<PrepareRequestMessage>(QuackMessage.Deserialize(msg.ToBytes()));
        Assert.Equal("SELECT 1", parsed.SqlQuery);
        Assert.Equal((Int128)42, parsed.QueryUuid);
        Assert.Null(parsed.InlineRows);
    }

    [Fact]
    public void Prepare_Request_InlineRowsZero_IsWritten()
    {
        // inline_rows is an optional_idx: 0 is a real value, distinct from unset.
        PrepareRequestMessage msg = new() { ConnectionId = "abc", SqlQuery = "INSERT ...", QueryUuid = 7, InlineRows = 0 };
        PrepareRequestMessage parsed = Assert.IsType<PrepareRequestMessage>(QuackMessage.Deserialize(msg.ToBytes()));
        Assert.Equal(0UL, parsed.InlineRows);
    }

    [Fact]
    public void FetchResponse_FromServerShapedBytes_ReadsTrailingChunkBlob()
    {
        // What QuackPrependHeader + QuackChunkPayloadWriter produce: header,
        // body {1: chunk_count, 3: batch_index}, then the chunks, each a bare
        // object (no nullable byte, no field-300 wrapper).
        DuckDbChunk chunk = ChunkBuilder.OneColumn(
            new LogicalType(LogicalTypeId.Integer),
            new FixedSizeColumn
            {
                Type = new LogicalType(LogicalTypeId.Integer),
                Count = 2,
                Data = ChunkBuilder.Int32Bytes(5, 6),
                ElementSize = 4,
            });

        ArrayBufferWriter<byte> writer = new();
        BinarySerializer s = new(writer);
        s.BeginObject();
        s.WriteProperty(fieldId: 1, (byte)MessageType.FetchResponse);
        s.WriteProperty(fieldId: 3, ulong.MaxValue); // client_query_id unset
        s.EndObject();
        s.BeginObject();
        s.WriteProperty(fieldId: 1, 2UL);            // chunk_count
        s.WriteProperty(fieldId: 3, 1UL);            // batch_index
        s.EndObject();
        DataChunkWriter.Write(s, chunk);
        DataChunkWriter.Write(s, chunk);

        FetchResponseMessage parsed = Assert.IsType<FetchResponseMessage>(QuackMessage.Deserialize(writer.WrittenMemory));
        Assert.False(parsed.IsEndOfStream);
        Assert.Equal(1UL, parsed.BatchIndex);
        Assert.Null(parsed.TotalBatches);
        Assert.Equal(2, parsed.Results.Count);
        FixedSizeColumn col = Assert.IsType<FixedSizeColumn>(parsed.Results[1].Columns[0]);
        Assert.Equal(6, BinaryPrimitives.ReadInt32LittleEndian(col.GetBytes(1)));
    }

    [Fact]
    public void FetchResponse_Terminal_CarriesTotalBatches()
    {
        FetchResponseMessage terminal = new() { TotalBatches = 3 };
        FetchResponseMessage parsed = Assert.IsType<FetchResponseMessage>(QuackMessage.Deserialize(terminal.ToBytes()));
        Assert.True(parsed.IsEndOfStream);
        Assert.Equal(3UL, parsed.TotalBatches);
        Assert.Null(parsed.BatchIndex);
    }

    [Fact]
    public void SendDataRequest_RoundTripsWithChunks()
    {
        DuckDbChunk chunk = ChunkBuilder.OneColumn(
            new LogicalType(LogicalTypeId.Integer),
            new FixedSizeColumn
            {
                Type = new LogicalType(LogicalTypeId.Integer),
                Count = 3,
                Data = ChunkBuilder.Int32Bytes(1, 2, 3),
                ElementSize = 4,
            });
        SendDataRequestMessage msg = new() { ConnectionId = "abc", StreamId = "s1", BatchIndex = 1, Chunks = [chunk] };

        SendDataRequestMessage parsed = Assert.IsType<SendDataRequestMessage>(QuackMessage.Deserialize(msg.ToBytes()));
        Assert.Equal("abc", parsed.ConnectionId);
        Assert.Equal("s1", parsed.StreamId);
        Assert.Equal(1UL, parsed.BatchIndex);
        Assert.Null(parsed.TotalBatches);
        DuckDbChunk round = Assert.Single(parsed.Chunks);
        Assert.Equal(3, round.RowCount);
    }

    [Fact]
    public void SendDataRequest_Terminal_HasNoChunksAndATotal()
    {
        SendDataRequestMessage msg = new() { ConnectionId = "abc", StreamId = "s1", TotalBatches = 0 };
        SendDataRequestMessage parsed = Assert.IsType<SendDataRequestMessage>(QuackMessage.Deserialize(msg.ToBytes()));
        Assert.Empty(parsed.Chunks);
        Assert.Equal(0UL, parsed.TotalBatches);
        Assert.Null(parsed.BatchIndex);
    }

    [Fact]
    public void SendDataResponse_UnsetAcceptBudget_RoundTrips()
    {
        SendDataResponseMessage msg = new();
        SendDataResponseMessage parsed = Assert.IsType<SendDataResponseMessage>(QuackMessage.Deserialize(msg.ToBytes()));
        Assert.Null(parsed.AcceptBudget);
    }

    [Fact]
    public void Cancel_Acknowledgement_Heartbeat_RoundTrip()
    {
        CancelRequestMessage cancel = Assert.IsType<CancelRequestMessage>(
            QuackMessage.Deserialize(new CancelRequestMessage { ConnectionId = "c", QueryUuid = 9 }.ToBytes()));
        Assert.Equal((Int128)9, cancel.QueryUuid);

        AcknowledgementMessage ack = Assert.IsType<AcknowledgementMessage>(
            QuackMessage.Deserialize(new AcknowledgementMessage { ConnectionId = "c", QueryUuid = 9 }.ToBytes()));
        Assert.Equal((Int128)9, ack.QueryUuid);

        HeartbeatRequestMessage heartbeat = Assert.IsType<HeartbeatRequestMessage>(
            QuackMessage.Deserialize(new HeartbeatRequestMessage { ConnectionId = "c" }.ToBytes()));
        Assert.Equal("c", heartbeat.ConnectionId);
    }

    [Fact]
    public void Success_And_Disconnect_AreEmptyBodies()
    {
        SuccessResponse s = new() { ConnectionId = "abc" };
        Assert.IsType<SuccessResponse>(QuackMessage.Deserialize(s.ToBytes()));
        DisconnectMessage d = new() { ConnectionId = "abc" };
        Assert.IsType<DisconnectMessage>(QuackMessage.Deserialize(d.ToBytes()));
    }

    [Fact]
    public void ErrorResponse_RoundTrips()
    {
        ErrorResponse e = new()
        {
            Message = "Table with name t does not exist!",
            ExceptionType = "Catalog",
            ExtraInfo = new Dictionary<string, string> { ["error_subtype"] = "MISSING_ENTRY", ["name"] = "t" },
            MustInvalidate = true,
        };
        ErrorResponse parsed = Assert.IsType<ErrorResponse>(QuackMessage.Deserialize(e.ToBytes()));
        Assert.Equal(e.Message, parsed.Message);
        Assert.Equal("Catalog", parsed.ExceptionType);
        Assert.Equal("MISSING_ENTRY", parsed.ExtraInfo["error_subtype"]);
        Assert.Equal("t", parsed.ExtraInfo["name"]);
        Assert.True(parsed.MustInvalidate);
    }

    [Fact]
    public void ErrorResponse_MessageOnly_RoundTrips()
    {
        ErrorResponse parsed = Assert.IsType<ErrorResponse>(QuackMessage.Deserialize(new ErrorResponse { Message = "boom" }.ToBytes()));
        Assert.Equal("boom", parsed.Message);
        Assert.Equal(string.Empty, parsed.ExceptionType);
        Assert.Empty(parsed.ExtraInfo);
        Assert.False(parsed.MustInvalidate);
    }

    [Fact]
    public void ConnectionResponse_FromHandBuiltBytes()
    {
        // Build a ConnectionResponse on the wire by hand (since the server
        // produces these; we don't have a Serialize for it via the QuackMessage
        // abstraction but we can craft via BinarySerializer directly).
        ArrayBufferWriter<byte> writer = new();
        BinarySerializer s = new(writer);
        // Header object
        s.BeginObject();
        s.WriteProperty(fieldId: 1, (byte)MessageType.ConnectionResponse);
        s.WritePropertyWithDefault(fieldId: 2, "session-token-xyz");
        s.WriteFieldId(3);
        s.BeginNullable(false);
        s.EndNullable();
        s.EndObject();
        // Body object
        s.BeginObject();
        s.WritePropertyWithDefault(fieldId: 1, "v1.5.2");
        s.WritePropertyWithDefault(fieldId: 2, "linux_amd64");
        s.WritePropertyWithDefault(fieldId: 3, 3UL);
        s.WritePropertyWithDefault(fieldId: 4, 60UL);
        s.EndObject();

        QuackMessage parsed = QuackMessage.Deserialize(writer.WrittenMemory);

        ConnectionResponseMessage cr = Assert.IsType<ConnectionResponseMessage>(parsed);
        Assert.Equal("session-token-xyz", cr.ConnectionId);
        Assert.Equal("v1.5.2", cr.ServerDuckDbVersion);
        Assert.Equal("linux_amd64", cr.ServerPlatform);
        Assert.Equal(3UL, cr.QuackVersion);
        Assert.Equal(60UL, cr.HeartbeatTimeoutSeconds);
    }
}
