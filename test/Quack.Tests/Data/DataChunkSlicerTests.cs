// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.Buffers.Binary;
using Quack.Data;
using Quack.Types;

namespace Quack.Tests.Data;

public class DataChunkSlicerTests
{
    [Fact]
    public void Split_SmallChunk_IsReturnedAsIs()
    {
        DuckDbChunk chunk = IntChunk(Enumerable.Range(0, 10).ToArray());
        DuckDbChunk only = Assert.Single(DataChunkSlicer.Split(chunk));
        Assert.Same(chunk, only);
    }

    [Fact]
    public void Split_LargeChunk_ProducesVectorSizedPiecesInOrder()
    {
        int[] values = Enumerable.Range(0, 5000).ToArray();
        List<DuckDbChunk> pieces = DataChunkSlicer.Split(IntChunk(values)).ToList();

        Assert.Equal([2048, 2048, 904], pieces.Select(p => p.RowCount));
        int expected = 0;
        foreach (DuckDbChunk piece in pieces)
        {
            FixedSizeColumn col = Assert.IsType<FixedSizeColumn>(piece.Columns[0]);
            for (int i = 0; i < piece.RowCount; i++)
            {
                Assert.Equal(expected++, BinaryPrimitives.ReadInt32LittleEndian(col.GetBytes(i)));
            }
        }
    }

    [Fact]
    public void Slice_Validity_IsRebasedToTheSlice()
    {
        // 10 rows, rows 3 and 7 null.
        byte[] mask = new byte[ValidityMask.RequiredByteCount(10)];
        for (int i = 0; i < 10; i++)
        {
            if (i != 3 && i != 7) mask[i >> 3] |= (byte)(1 << (i & 7));
        }
        DuckDbColumn column = new VarBytesColumn
        {
            Type = new LogicalType(LogicalTypeId.Varchar),
            Count = 10,
            Validity = new ValidityMask(mask),
            Values = Enumerable.Range(0, 10)
                .Select(i => i is 3 or 7 ? (ReadOnlyMemory<byte>?)null : new byte[] { (byte)('a' + i) })
                .ToArray(),
        };

        VarBytesColumn slice = Assert.IsType<VarBytesColumn>(DataChunkSlicer.Slice(column, offset: 5, count: 4));

        Assert.Equal(4, slice.Count);
        Assert.False(slice.IsNull(0));
        Assert.True(slice.IsNull(2));   // original row 7
        Assert.Equal((byte)'f', slice.Values[0]!.Value.Span[0]);
        Assert.Equal((byte)'i', slice.Values[3]!.Value.Span[0]);
    }

    [Fact]
    public void Slice_List_RebasesEntriesAndTrimsChild()
    {
        // Rows: [1,2], NULL, [3], [], [4,5,6]
        byte[] mask = new byte[ValidityMask.RequiredByteCount(5)];
        mask[0] = 0b0001_1101;
        LogicalType intType = new(LogicalTypeId.Integer);
        ListColumn list = new()
        {
            Type = new LogicalType(LogicalTypeId.List, new ListTypeInfo { ChildType = intType }),
            Count = 5,
            Validity = new ValidityMask(mask),
            Entries = [(0, 2), (0, 0), (2, 1), (3, 0), (3, 3)],
            Child = new FixedSizeColumn
            {
                Type = intType,
                Count = 6,
                Data = ChunkBuilder.Int32Bytes(1, 2, 3, 4, 5, 6),
                ElementSize = 4,
            },
        };

        ListColumn slice = Assert.IsType<ListColumn>(DataChunkSlicer.Slice(list, offset: 2, count: 3));

        Assert.Equal([(0UL, 1UL), (0UL, 0UL), (1UL, 3UL)], slice.Entries);
        FixedSizeColumn child = Assert.IsType<FixedSizeColumn>(slice.Child);
        Assert.Equal(4, child.Count);
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(child.GetBytes(0)));
        Assert.Equal(6, BinaryPrimitives.ReadInt32LittleEndian(child.GetBytes(3)));
    }

    private static DuckDbChunk IntChunk(int[] values) => ChunkBuilder.OneColumn(
        new LogicalType(LogicalTypeId.Integer),
        new FixedSizeColumn
        {
            Type = new LogicalType(LogicalTypeId.Integer),
            Count = values.Length,
            Data = ChunkBuilder.Int32Bytes(values),
            ElementSize = 4,
        });
}
