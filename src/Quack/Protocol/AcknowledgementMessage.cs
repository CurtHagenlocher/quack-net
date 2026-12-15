// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Quack.Serialization;

namespace Quack.Protocol;

// Tells the server the client has the whole result of QueryUuid, so it can
// drop the replay cache it keeps when quack_enable_reconnects is on. A no-op
// (SuccessResponse) when nothing is cached.
public sealed record AcknowledgementMessage : QuackMessage
{
    public override MessageType MessageType => MessageType.Acknowledgement;

    public Int128 QueryUuid { get; init; }

    internal override void SerializeBody(BinarySerializer s)
    {
        if (QueryUuid != Int128.Zero)
        {
            s.WriteProperty(fieldId: 1, QueryUuid);
        }
    }

    internal static AcknowledgementMessage DeserializeBody(BinaryDeserializer d)
    {
        Int128 queryUuid = Int128.Zero;
        if (d.TryBeginProperty(fieldId: 1)) queryUuid = d.ReadHugeInt();
        return new AcknowledgementMessage { QueryUuid = queryUuid };
    }
}
