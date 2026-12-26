#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;

namespace AlgernonsTerrainSampler;

/// <summary>
/// One block column in chunks that are not the world's, for running a world generator's own code over it: a mod that
/// changes how vanilla makes a column is then followed by running it, not by a copy of it. It holds only what such code
/// asks for; anything else throws. For one thread at a time.
/// </summary>
internal sealed class StandInColumn : IChunkColumnGenerateRequest
{
    private const int ChunkSize = Mapping.CHUNK_SIZE;
    private const ushort Far = ushort.MaxValue;

    private readonly int[] blocks;
    private readonly ushort[] heights = new ushort[ChunkSize * ChunkSize];
    private readonly ushort[] riverDistances = new ushort[ChunkSize * ChunkSize];
    private int column;

    public StandInColumn(int mapSizeY)
    {
        this.blocks = new int[mapSizeY];
        Array.Fill(this.riverDistances, Far);
        IMapRegion region = StandIn.Of<IMapRegion>((method, _) => method switch
        {
            "get_RockStrata" => this.RockStrata,
            _ => throw new NotSupportedException(method),
        });
        IMapChunk map = StandIn.Of<IMapChunk>((method, _) => method switch
        {
            "get_MapRegion" => region,
            "get_WorldGenTerrainHeightMap" or "get_RainHeightMap" => this.heights,
            "GetModdata" => this.riverDistances,
            "set_YMax" => null,
            _ => throw new NotSupportedException(method),
        });
        this.MapChunk = map;
        this.Chunks = [.. Enumerable.Range(0, mapSizeY / ChunkSize).Select(y =>
        {
            Blocks blocks = new(this, y * ChunkSize);
            return StandIn.Of<IServerChunk>((method, _) => method switch
            {
                "get_Data" => blocks,
                "get_MapChunk" => map,
                _ => throw new NotSupportedException(method),
            });
        })];
    }

    public IServerChunk[] Chunks { get; }

    public IMapChunk MapChunk { get; }

    public ushort[] Heights => this.heights;

    /// <summary>The rock strata maps of the column's region.</summary>
    public IntDataMap2D[] RockStrata { get; set; } = [];

    public int ChunkX { get; private set; }

    public int ChunkZ { get; private set; }

    public ITreeAttribute? ChunkGenParams => null;

    public ushort[][]? NeighbourTerrainHeight => null;

    public bool RequiresChunkBorderSmoothing => false;

    /// <summary>The column's height.</summary>
    public int Height => this.heights[this.column];

    public int this[int y] => this.blocks[y];

    /// <summary>Makes this the column at a place, of <paramref name="block"/> up to its height.</summary>
    public void Set(int worldX, int worldZ, int height, int block, ushort riverDistance = Far)
    {
        this.heights[this.column] = 0;
        this.riverDistances[this.column] = Far;
        (this.ChunkX, this.ChunkZ) = (worldX / ChunkSize, worldZ / ChunkSize);
        this.column = (worldZ % ChunkSize * ChunkSize) + (worldX % ChunkSize);
        this.heights[this.column] = (ushort)height;
        this.riverDistances[this.column] = riverDistance;
        Array.Fill(this.blocks, block, 0, height + 1);
        Array.Clear(this.blocks, height + 1, this.blocks.Length - height - 1);
    }

    /// <summary>The blocks of one chunk of the column. Whichever column is asked for, this one answers.</summary>
    private sealed class Blocks(StandInColumn owner, int bottom) : IChunkBlocks
    {
        public int Length => ChunkSize * ChunkSize * ChunkSize;

        public int this[int index3d]
        {
            get => owner.blocks[bottom + (index3d / (ChunkSize * ChunkSize))];
            set => owner.blocks[bottom + (index3d / (ChunkSize * ChunkSize))] = value;
        }

        public int GetBlockId(int index3d, int layer) => this[index3d];

        public int GetBlockIdUnsafe(int index3d) => this[index3d];

        public void SetBlockUnsafe(int index3d, int value) => this[index3d] = value;

        public void SetBlockAir(int index3d) => this[index3d] = 0;

        public void SetFluid(int index3d, int value)
        {
        }

        public int GetFluid(int index3d) => 0;

        public void TakeBulkReadLock()
        {
        }

        public void ReleaseBulkReadLock()
        {
        }

        public void ClearBlocks() => throw new NotSupportedException();

        public void ClearBlocksAndPrepare() => throw new NotSupportedException();

        public void SetBlockBulk(int index3d, int lenX, int lenZ, int value) => throw new NotSupportedException();

        public bool ContainsBlock(int blockId) => throw new NotSupportedException();

        public void FuzzyListBlockIds(List<int> reusableList) => throw new NotSupportedException();
    }
}

/// <summary>An interface answered by a function of the method's name and its arguments.</summary>
public class StandIn : DispatchProxy
{
    private System.Func<string, object?[]?, object?> answer = null!;

    internal static T Of<T>(System.Func<string, object?[]?, object?> answer)
        where T : class
    {
        T made = Create<T, StandIn>();
        ((StandIn)(object)made).answer = answer;
        return made;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args) => this.answer(method!.Name, args);
}
