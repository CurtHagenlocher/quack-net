// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;

namespace Quack.Types;

// Renders a LogicalType as DuckDB SQL type syntax, e.g. for a cast target such
// as NULL::STRUCT("c0" INTEGER, "c1" VARCHAR[]). Mirrors LogicalType::ToString
// in DuckDB 2.0, but always emits a name DuckDB's parser accepts (ToString
// prints the enum name for some types, such as TIMESTAMP_SEC, that are not
// valid type names).
internal static class LogicalTypeSql
{
    public static string ToSql(LogicalType type)
    {
        StringBuilder sb = new();
        Append(sb, type);
        return sb.ToString();
    }

    public static string QuoteIdentifier(string identifier)
        => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public static string QuoteLiteral(string value)
        => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static void Append(StringBuilder sb, LogicalType type)
    {
        switch (type.Id)
        {
            case LogicalTypeId.Boolean: sb.Append("BOOLEAN"); return;
            case LogicalTypeId.TinyInt: sb.Append("TINYINT"); return;
            case LogicalTypeId.SmallInt: sb.Append("SMALLINT"); return;
            case LogicalTypeId.Integer: sb.Append("INTEGER"); return;
            case LogicalTypeId.BigInt: sb.Append("BIGINT"); return;
            case LogicalTypeId.HugeInt: sb.Append("HUGEINT"); return;
            case LogicalTypeId.UTinyInt: sb.Append("UTINYINT"); return;
            case LogicalTypeId.USmallInt: sb.Append("USMALLINT"); return;
            case LogicalTypeId.UInteger: sb.Append("UINTEGER"); return;
            case LogicalTypeId.UBigInt: sb.Append("UBIGINT"); return;
            case LogicalTypeId.UHugeInt: sb.Append("UHUGEINT"); return;
            case LogicalTypeId.Float: sb.Append("FLOAT"); return;
            case LogicalTypeId.Double: sb.Append("DOUBLE"); return;
            case LogicalTypeId.Date: sb.Append("DATE"); return;
            case LogicalTypeId.Time: sb.Append("TIME"); return;
            case LogicalTypeId.TimeNs: sb.Append("TIME_NS"); return;
            case LogicalTypeId.TimeTz: sb.Append("TIMETZ"); return;
            case LogicalTypeId.Timestamp: sb.Append("TIMESTAMP"); return;
            case LogicalTypeId.TimestampSec: sb.Append("TIMESTAMP_S"); return;
            case LogicalTypeId.TimestampMs: sb.Append("TIMESTAMP_MS"); return;
            case LogicalTypeId.TimestampNs: sb.Append("TIMESTAMP_NS"); return;
            case LogicalTypeId.TimestampTz: sb.Append("TIMESTAMPTZ"); return;
            case LogicalTypeId.TimestampTzNs: sb.Append("TIMESTAMPTZ_NS"); return;
            case LogicalTypeId.Interval: sb.Append("INTERVAL"); return;
            case LogicalTypeId.Uuid: sb.Append("UUID"); return;
            case LogicalTypeId.Varchar:
            case LogicalTypeId.Char:
                sb.Append("VARCHAR");
                return;
            case LogicalTypeId.Blob: sb.Append("BLOB"); return;
            case LogicalTypeId.Bit: sb.Append("BIT"); return;
            case LogicalTypeId.BigNum: sb.Append("BIGNUM"); return;
            case LogicalTypeId.Geometry: sb.Append("GEOMETRY"); return;

            case LogicalTypeId.Decimal when type.TypeInfo is DecimalTypeInfo dec:
                sb.Append(CultureInfo.InvariantCulture, $"DECIMAL({dec.Width},{dec.Scale})");
                return;

            case LogicalTypeId.Enum when type.TypeInfo is EnumTypeInfo en:
                sb.Append("ENUM(");
                for (int i = 0; i < en.Values.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(QuoteLiteral(en.Values[i]));
                }
                sb.Append(')');
                return;

            case LogicalTypeId.List when type.TypeInfo is ListTypeInfo list:
                Append(sb, list.ChildType);
                sb.Append("[]");
                return;

            case LogicalTypeId.Array when type.TypeInfo is ArrayTypeInfo array:
                Append(sb, array.ChildType);
                sb.Append(CultureInfo.InvariantCulture, $"[{array.Size}]");
                return;

            case LogicalTypeId.Map when type.TypeInfo is ListTypeInfo map
                                      && map.ChildType.TypeInfo is StructTypeInfo entry
                                      && entry.ChildTypes.Count == 2:
                sb.Append("MAP(");
                Append(sb, entry.ChildTypes[0].Value);
                sb.Append(", ");
                Append(sb, entry.ChildTypes[1].Value);
                sb.Append(')');
                return;

            case LogicalTypeId.Struct when type.TypeInfo is StructTypeInfo st:
                AppendMembers(sb, "STRUCT", st.ChildTypes, skip: 0, named: true);
                return;

            case LogicalTypeId.Tuple when type.TypeInfo is StructTypeInfo tuple:
                AppendMembers(sb, "TUPLE", tuple.ChildTypes, skip: 0, named: false);
                return;

            // DuckDB's UNION is STRUCT(tag UTINYINT, members...): the first
            // child is the tag and is not part of the SQL type.
            case LogicalTypeId.Union when type.TypeInfo is StructTypeInfo un:
                AppendMembers(sb, "UNION", un.ChildTypes, skip: 1, named: true);
                return;

            default:
                throw new NotSupportedException(
                    $"Cannot express DuckDB type '{type}' as SQL type syntax.");
        }
    }

    private static void AppendMembers(
        StringBuilder sb, string keyword, IReadOnlyList<KeyValuePair<string, LogicalType>> members, int skip, bool named)
    {
        sb.Append(keyword).Append('(');
        for (int i = skip; i < members.Count; i++)
        {
            if (i > skip) sb.Append(", ");
            if (named)
            {
                sb.Append(QuoteIdentifier(members[i].Key)).Append(' ');
            }
            Append(sb, members[i].Value);
        }
        sb.Append(')');
    }
}
