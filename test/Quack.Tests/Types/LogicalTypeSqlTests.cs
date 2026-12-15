// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Quack.Types;

namespace Quack.Tests.Types;

public class LogicalTypeSqlTests
{
    [Theory]
    [InlineData(LogicalTypeId.Integer, "INTEGER")]
    [InlineData(LogicalTypeId.TimestampSec, "TIMESTAMP_S")]
    [InlineData(LogicalTypeId.TimestampTz, "TIMESTAMPTZ")]
    [InlineData(LogicalTypeId.TimestampTzNs, "TIMESTAMPTZ_NS")]
    [InlineData(LogicalTypeId.TimeTz, "TIMETZ")]
    [InlineData(LogicalTypeId.TimeNs, "TIME_NS")]
    [InlineData(LogicalTypeId.Geometry, "GEOMETRY")]
    public void Primitive(LogicalTypeId id, string expected)
        => Assert.Equal(expected, LogicalTypeSql.ToSql(new LogicalType(id)));

    [Fact]
    public void Nested()
    {
        LogicalType intType = new(LogicalTypeId.Integer);
        LogicalType varchar = new(LogicalTypeId.Varchar);
        LogicalType type = new(LogicalTypeId.Struct, new StructTypeInfo
        {
            ChildTypes =
            [
                new("a\"b", new LogicalType(LogicalTypeId.List, new ListTypeInfo { ChildType = intType })),
                new("d", new LogicalType(LogicalTypeId.Decimal, new DecimalTypeInfo { Width = 18, Scale = 3 })),
                new("arr", new LogicalType(LogicalTypeId.Array, new ArrayTypeInfo { ChildType = varchar, Size = 4 })),
                new("m", new LogicalType(LogicalTypeId.Map, new ListTypeInfo
                {
                    ChildType = new LogicalType(LogicalTypeId.Struct, new StructTypeInfo
                    {
                        ChildTypes = [new("key", varchar), new("value", intType)],
                    }),
                })),
                new("u", new LogicalType(LogicalTypeId.Union, new StructTypeInfo
                {
                    ChildTypes = [new("", new LogicalType(LogicalTypeId.UTinyInt)), new("i", intType), new("s", varchar)],
                })),
                new("e", new LogicalType(LogicalTypeId.Enum, new EnumTypeInfo { Values = ["x", "it's"] })),
            ],
        });

        Assert.Equal(
            "STRUCT(\"a\"\"b\" INTEGER[], \"d\" DECIMAL(18,3), \"arr\" VARCHAR[4], \"m\" MAP(VARCHAR, INTEGER), "
            + "\"u\" UNION(\"i\" INTEGER, \"s\" VARCHAR), \"e\" ENUM('x', 'it''s'))",
            LogicalTypeSql.ToSql(type));
    }
}
