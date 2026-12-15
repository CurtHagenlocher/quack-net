// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Quack.Serialization;

namespace Quack.Protocol;

// Success reply to a SendDataRequestMessage. accept_budget is a placeholder
// for future flow control (unset = unbounded); the server always writes the
// field, and clients currently ignore it.
public sealed record SendDataResponseMessage : QuackMessage
{
    public override MessageType MessageType => MessageType.SendDataResponse;

    public ulong? AcceptBudget { get; init; }

    internal override void SerializeBody(BinarySerializer s)
    {
        s.WriteProperty(fieldId: 1, OptionalIdx.Encode(AcceptBudget));
    }

    internal static SendDataResponseMessage DeserializeBody(BinaryDeserializer d)
    {
        d.BeginProperty(fieldId: 1);
        return new SendDataResponseMessage { AcceptBudget = OptionalIdx.Decode(d.ReadUInt64()) };
    }
}
