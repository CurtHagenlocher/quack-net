// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Quack.Serialization;

namespace Quack.Protocol;

// duckdb::optional_idx on the wire: a single uint64 LEB128, with
// DConstants::INVALID_INDEX ((idx_t)-1 == ulong.MaxValue) meaning "unset".
internal static class OptionalIdx
{
    public const ulong Invalid = ulong.MaxValue;

    public static ulong Encode(ulong? value)
    {
        if (value == Invalid)
        {
            throw new SerializationException("optional_idx cannot hold ulong.MaxValue; it is the 'unset' sentinel.");
        }
        return value ?? Invalid;
    }

    public static ulong? Decode(ulong raw) => raw == Invalid ? null : raw;
}
