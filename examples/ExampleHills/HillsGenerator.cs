#nullable enable
using System;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace ExampleHills;

/// <summary>A terrain mod that knows nothing of the sampler: it raises hills on the land the game has just made.</summary>
public sealed class HillsGenerator : ModSystem
{
    private const int Size = GlobalConstants.ChunkSize;

    private ICoreServerAPI? api;
    private int rock;

    /// <summary>The hills of this world, from when its generators start.</summary>
    public HillShape? Shape { get; private set; }

    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

    // After the game's GenTerra (0) and before its rock strata (0.1), which turn the plain rock into the region's.
    public override double ExecuteOrder() => 0.05;

    public override void StartServerSide(ICoreServerAPI api)
    {
        this.api = api;
        api.Event.InitWorldGenerator(this.Init, "standard");
        api.Event.ChunkColumnGeneration(this.Raise, EnumWorldGenPass.Terrain, "standard");
    }

    private void Init()
    {
        this.Shape = new HillShape(this.api!.WorldManager.Seed, this.api.World.SeaLevel, this.api.WorldManager.MapSizeY);
        this.rock = this.api.World.GetBlock(new AssetLocation("game:rock-granite"))!.Id;
    }

    private void Raise(IChunkColumnGenerateRequest request)
    {
        IMapChunk map = request.Chunks[0].MapChunk;
        int highest = map.YMax;
        for (int z = 0; z < Size; z++)
        {
            for (int x = 0; x < Size; x++)
            {
                int at = (z * Size) + x;
                int ground = map.WorldGenTerrainHeightMap[at];
                int raised = this.Shape!.Raised((request.ChunkX * Size) + x, (request.ChunkZ * Size) + z, ground);
                for (int y = ground + 1; y <= raised; y++)
                    request.Chunks[y / Size].Data[(((y % Size) * Size) + z) * Size + x] = this.rock;

                map.WorldGenTerrainHeightMap[at] = (ushort)raised;
                map.RainHeightMap[at] = Math.Max(map.RainHeightMap[at], (ushort)raised);
                highest = Math.Max(highest, raised);
            }
        }

        map.YMax = (ushort)highest;
    }
}
