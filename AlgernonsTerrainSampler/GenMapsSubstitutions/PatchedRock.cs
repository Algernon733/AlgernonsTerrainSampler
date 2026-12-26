#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.GenMapsSubstitutions;

/// <summary>
/// The top rock where a mod has patched how vanilla fills a column with rock (<c>GenRockStrataNew.genBlockColumn</c>; Rock
/// Strata Variety does): the patched method itself is run, on a generator and a column of the sampler's own.
/// </summary>
/// <remarks>The generator keeps the column it is at in fields, so each thread has one.</remarks>
internal sealed class PatchedRock
{
    private static readonly AccessTools.FieldRef<GenRockStrataNew, IMapChunk> mapChunk = AccessTools.FieldRefAccess<GenRockStrataNew, IMapChunk>("mapChunk");
    private static readonly AccessTools.FieldRef<GenRockStrataNew, ushort[]> heightMap = AccessTools.FieldRefAccess<GenRockStrataNew, ushort[]>("heightMap");
    private static readonly AccessTools.FieldRef<GenRockStrataNew, int> chunkInRegionBlocksX = AccessTools.FieldRefAccess<GenRockStrataNew, int>("rdx");
    private static readonly AccessTools.FieldRef<GenRockStrataNew, int> chunkInRegionBlocksZ = AccessTools.FieldRefAccess<GenRockStrataNew, int>("rdz");
    private static readonly AccessTools.FieldRef<GenRockStrataNew, LerpedWeightedIndex2DMap> provinceMap = AccessTools.FieldRefAccess<GenRockStrataNew, LerpedWeightedIndex2DMap>("map");
    private static readonly AccessTools.FieldRef<GenRockStrataNew, float> lerpMapInv = AccessTools.FieldRefAccess<GenRockStrataNew, float>("lerpMapInv");
    private static readonly AccessTools.FieldRef<GenRockStrataNew, float> chunkInRegionX = AccessTools.FieldRefAccess<GenRockStrataNew, float>("chunkInRegionX");
    private static readonly AccessTools.FieldRef<GenRockStrataNew, float> chunkInRegionZ = AccessTools.FieldRefAccess<GenRockStrataNew, float>("chunkInRegionZ");

    private readonly ICoreServerAPI api;
    private readonly int chunksInRegion;
    private readonly object making = new();
    private readonly ThreadLocal<(GenRockStrataNew Generator, StandInColumn Column)> own;

    private PatchedRock(ICoreServerAPI api)
    {
        this.api = api;
        this.chunksInRegion = api.WorldManager.RegionSize / Mapping.CHUNK_SIZE;
        this.own = new(this.Make);
        _ = this.own.Value;
    }

    /// <summary>For this world, or null when nobody has patched the method.</summary>
    public static PatchedRock? TryCreate(ICoreServerAPI api)
    {
        MethodInfo column = AccessTools.Method(typeof(GenRockStrataNew), nameof(GenRockStrataNew.genBlockColumn));
        if (column == null || Harmony.GetPatchInfo(column) is not { } patches || !patches.Owners.Any())
            return null;

        PatchedRock made = new(api);
        api.Logger.Notification("AlgernonsTerrainSampler: the rock strata are changed by {0}; its own code is asked for the top rock.", string.Join(", ", patches.Owners));
        return made;
    }

    /// <summary>The block at the top of a column, the world's default rock where no stratum reaches it.</summary>
    public int TopBlock(LerpedWeightedIndex2DMap provinces, IntDataMap2D[] strata, int worldX, int worldZ, int height)
    {
        (GenRockStrataNew generator, StandInColumn column) = this.own.Value;
        column.Set(worldX, worldZ, height, generator.rockBlockId);
        column.RockStrata = strata;

        // GenRockStrataNew.preLoad, without its cache of province maps, which is never emptied.
        float inverse = 1f / TerraGenConfig.geoProvMapScale;
        int x = column.ChunkX % this.chunksInRegion, z = column.ChunkZ % this.chunksInRegion;
        mapChunk(generator) = column.MapChunk;
        heightMap(generator) = column.Heights;
        chunkInRegionBlocksX(generator) = x;
        chunkInRegionBlocksZ(generator) = z;
        provinceMap(generator) = provinces;
        lerpMapInv(generator) = inverse;
        chunkInRegionX(generator) = x * inverse * Mapping.CHUNK_SIZE;
        chunkInRegionZ(generator) = z * inverse * Mapping.CHUNK_SIZE;
        generator.genBlockColumn(column.Chunks, column.ChunkX, column.ChunkZ, worldX % Mapping.CHUNK_SIZE, worldZ % Mapping.CHUNK_SIZE);
        return column[height];
    }

    private (GenRockStrataNew Generator, StandInColumn Column) Make()
    {
        lock (this.making)
        {
            GenRockStrataNew generator = new();
            generator.setApi(this.api);
            generator.initWorldGen();
            return (generator, new StandInColumn(this.api.WorldManager.MapSizeY));
        }
    }
}
