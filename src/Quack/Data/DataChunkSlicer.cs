// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

namespace Quack.Data;

// Splits a DuckDbChunk into row ranges. DuckDB's execution engine processes
// at most STANDARD_VECTOR_SIZE (2048) rows per chunk, and with quack v3 a
// chunk the client sends goes straight into the INSERT pipeline (quack v1's
// APPEND re-chunked on the server; v3 does not), so larger chunks must be
// split on this side.
internal static class DataChunkSlicer
{
    public const int StandardVectorSize = 2048;

    public static IEnumerable<DuckDbChunk> Split(DuckDbChunk chunk, int maxRows = StandardVectorSize)
    {
        if (chunk.RowCount <= maxRows)
        {
            yield return chunk;
            yield break;
        }
        for (int offset = 0; offset < chunk.RowCount; offset += maxRows)
        {
            int count = Math.Min(maxRows, chunk.RowCount - offset);
            DuckDbColumn[] columns = new DuckDbColumn[chunk.Columns.Count];
            for (int i = 0; i < columns.Length; i++)
            {
                columns[i] = Slice(chunk.Columns[i], offset, count);
            }
            yield return new DuckDbChunk { Types = chunk.Types, Columns = columns, RowCount = count };
        }
    }

    public static DuckDbColumn Slice(DuckDbColumn column, int offset, int count)
    {
        if (offset == 0 && count == column.Count)
        {
            return column;
        }
        if (offset < 0 || count < 0 || offset + count > column.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(offset), $"Row range [{offset}, {offset + count}) is outside a column of {column.Count} rows.");
        }

        ValidityMask validity = SliceValidity(column.Validity, offset, count);
        switch (column)
        {
            case FixedSizeColumn fixedSize:
                return new FixedSizeColumn
                {
                    Type = column.Type,
                    Count = count,
                    Validity = validity,
                    ElementSize = fixedSize.ElementSize,
                    Data = fixedSize.Data.Slice(offset * fixedSize.ElementSize, count * fixedSize.ElementSize),
                };
            case VarBytesColumn varBytes:
                return new VarBytesColumn
                {
                    Type = column.Type,
                    Count = count,
                    Validity = validity,
                    Values = varBytes.Values.AsSpan(offset, count).ToArray(),
                };
            case StructColumn structColumn:
            {
                DuckDbColumn[] fields = new DuckDbColumn[structColumn.Fields.Length];
                for (int i = 0; i < fields.Length; i++)
                {
                    fields[i] = Slice(structColumn.Fields[i], offset, count);
                }
                return new StructColumn { Type = column.Type, Count = count, Validity = validity, Fields = fields };
            }
            case ArrayColumn arrayColumn:
            {
                int size = checked((int)arrayColumn.ArraySize);
                return new ArrayColumn
                {
                    Type = column.Type,
                    Count = count,
                    Validity = validity,
                    ArraySize = arrayColumn.ArraySize,
                    Child = Slice(arrayColumn.Child, checked(offset * size), checked(count * size)),
                };
            }
            case ListColumn listColumn:
                return SliceList(listColumn, offset, count, validity);
            default:
                throw new NotSupportedException(
                    $"Cannot slice a column of kind '{column.GetType().Name}' (type {column.Type}).");
        }
    }

    // Keeps only the part of the child the sliced rows reference, and rebases
    // the entries onto it, so each slice does not re-send the whole child.
    private static ListColumn SliceList(ListColumn column, int offset, int count, ValidityMask validity)
    {
        ulong start = ulong.MaxValue;
        ulong end = 0;
        for (int i = offset; i < offset + count; i++)
        {
            (ulong entryOffset, ulong length) = column.Entries[i];
            if (column.Validity.IsNull(i) || length == 0)
            {
                continue;
            }
            start = Math.Min(start, entryOffset);
            end = Math.Max(end, entryOffset + length);
        }
        if (start == ulong.MaxValue)
        {
            start = 0;
            end = 0;
        }

        (ulong Offset, ulong Length)[] entries = new (ulong, ulong)[count];
        for (int i = 0; i < count; i++)
        {
            (ulong entryOffset, ulong length) = column.Entries[offset + i];
            entries[i] = column.Validity.IsNull(offset + i) || length == 0
                ? (0, 0)
                : (entryOffset - start, length);
        }

        return new ListColumn
        {
            Type = column.Type,
            Count = count,
            Validity = validity,
            Entries = entries,
            Child = Slice(column.Child, checked((int)start), checked((int)(end - start))),
        };
    }

    private static ValidityMask SliceValidity(ValidityMask validity, int offset, int count)
    {
        if (validity.IsAllValid)
        {
            return ValidityMask.AllValid;
        }
        byte[] bytes = new byte[ValidityMask.RequiredByteCount(count)];
        bool anyNull = false;
        for (int i = 0; i < count; i++)
        {
            if (validity.IsValid(offset + i))
            {
                bytes[i >> 3] |= (byte)(1 << (i & 7));
            }
            else
            {
                anyNull = true;
            }
        }
        if (!anyNull)
        {
            return ValidityMask.AllValid;
        }
        // Bits past `count` stay clear; DuckDB ignores them.
        return new ValidityMask(bytes);
    }
}
