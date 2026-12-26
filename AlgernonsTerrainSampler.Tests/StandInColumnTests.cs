#nullable enable
using AlgernonsTerrainSampler;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace AlgernonsTerrainSampler.Tests;

public class StandInColumnTests
{
    private const int Rock = 7;

    [Fact]
    public void AColumnIsRockToItsHeightAndEmptyAbove()
    {
        StandInColumn column = new(256);
        column.Set(70, 131, 120, Rock);

        Assert.Equal((2, 4), (column.ChunkX, column.ChunkZ));
        Assert.Equal(Rock, column[120]);
        Assert.Equal(0, column[121]);
        Assert.Equal(120, column.Heights[(3 * 32) + 6]);
        Assert.Equal(1, System.Linq.Enumerable.Count(column.Heights, height => height != 0));
    }

    [Fact]
    public void WhatAGeneratorWritesInItsChunksIsRead()
    {
        StandInColumn column = new(256);
        column.Set(70, 131, 120, Rock);
        IChunkBlocks blocks = column.Chunks[3].Data;
        int index = (((((120 % 32) * 32) + 3) * 32) + 6);

        Assert.Equal(Rock, blocks.GetBlockIdUnsafe(index));
        blocks.SetBlockUnsafe(index, 9);
        Assert.Equal(9, column[120]);
        Assert.Equal(Rock, column[119]);
    }

    [Fact]
    public void ALoweredHeightIsReadAndNothingIsLeftForTheNextColumn()
    {
        StandInColumn column = new(256);
        column.Set(6, 3, 120, Rock, riverDistance: 5);
        ushort[] distances = column.Chunks[0].MapChunk.GetModdata<ushort[]>("riverDistance");
        Assert.Equal(5, distances[(3 * 32) + 6]);
        column.Heights[(3 * 32) + 6] = 111;
        Assert.Equal(111, column.Height);

        column.Set(7, 3, 90, Rock);
        Assert.Equal(90, column.Height);
        Assert.Equal(0, column.Heights[(3 * 32) + 6]);
        Assert.Equal(ushort.MaxValue, distances[(3 * 32) + 6]);
        Assert.Equal(0, column[91]);
    }
}
