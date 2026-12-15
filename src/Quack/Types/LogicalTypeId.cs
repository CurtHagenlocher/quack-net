// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

namespace Quack.Types;

// Mirror of duckdb::LogicalTypeId
// (src/include/duckdb/common/types.hpp in duckdb/duckdb v2.0.x).
public enum LogicalTypeId : byte
{
    Invalid = 0,
    SqlNull = 1,
    Unknown = 2,
    Any = 3,
    Unbound = 4,
    Template = 5,
    Type = 6,
    Boolean = 10,
    TinyInt = 11,
    SmallInt = 12,
    Integer = 13,
    BigInt = 14,
    Date = 15,
    Time = 16,
    TimestampSec = 17,
    TimestampMs = 18,
    Timestamp = 19,
    TimestampNs = 20,
    Decimal = 21,
    Float = 22,
    Double = 23,
    Char = 24,
    Varchar = 25,
    Blob = 26,
    Interval = 27,
    UTinyInt = 28,
    USmallInt = 29,
    UInteger = 30,
    UBigInt = 31,
    TimestampTz = 32,
    // New in DuckDB 2.0.
    TimestampTzNs = 33,
    TimeTz = 34,
    TimeNs = 35,
    Bit = 36,
    StringLiteral = 37,
    IntegerLiteral = 38,
    BigNum = 39,
    UHugeInt = 49,
    HugeInt = 50,
    Pointer = 51,
    Validity = 53,
    Uuid = 54,
    Geometry = 60,
    Struct = 100,
    List = 101,
    Map = 102,
    Table = 103,
    Enum = 104,
    // LEGACY_AGGREGATE_STATE in DuckDB 2.0; the server converts it to BLOB.
    AggregateState = 105,
    Lambda = 106,
    Union = 107,
    Array = 108,
    Variant = 109,
    // New in DuckDB 2.0: an unnamed STRUCT. Same physical layout and type
    // info (STRUCT_TYPE_INFO, children with empty names) as STRUCT.
    Tuple = 110,
}
