// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Quack.Serialization;

namespace Quack.Protocol;

public sealed record PrepareRequestMessage : QuackMessage
{
    public override MessageType MessageType => MessageType.PrepareRequest;

    public string SqlQuery { get; init; } = string.Empty;

    // Client-chosen id for this query. FETCH, CANCEL and ACKNOWLEDGEMENT name
    // it. Must be non-zero: the server reserves 0 for its own catalog traffic
    // and will not retain or cache a result for it.
    public Int128 QueryUuid { get; init; }

    // Upper bound on the rows the PREPARE response may carry inline. Null
    // uses the server's quack_prepare_inline_rows setting. 0 makes PREPARE
    // answer before the query produces a row, which a statement that waits
    // on client data (scan_data_from_quack_client) requires.
    public ulong? InlineRows { get; init; }

    internal override void SerializeBody(BinarySerializer s)
    {
        s.WritePropertyWithDefault(fieldId: 1, SqlQuery);
        s.WriteProperty(fieldId: 2, QueryUuid);
        if (InlineRows is ulong inlineRows)
        {
            s.WriteProperty(fieldId: 3, OptionalIdx.Encode(inlineRows));
        }
    }

    internal static PrepareRequestMessage DeserializeBody(BinaryDeserializer d)
    {
        string sql = string.Empty;
        if (d.TryBeginProperty(fieldId: 1)) sql = d.ReadString();
        d.BeginProperty(fieldId: 2);
        Int128 queryUuid = d.ReadHugeInt();
        ulong? inlineRows = null;
        if (d.TryBeginProperty(fieldId: 3)) inlineRows = OptionalIdx.Decode(d.ReadUInt64());
        return new PrepareRequestMessage { SqlQuery = sql, QueryUuid = queryUuid, InlineRows = inlineRows };
    }
}
