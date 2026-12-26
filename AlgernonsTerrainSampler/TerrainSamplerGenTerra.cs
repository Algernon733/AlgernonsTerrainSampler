using System;
using System.Collections.Concurrent;
using System.Threading;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;
using Vintagestory.ServerMods.NoObf;
using AlgernonsTerrainSampler.Modules;
using AlgernonsTerrainSampler.Terrain;
using static AlgernonsTerrainSampler.Mapping;
using static AlgernonsTerrainSampler.Terrain.TerrainGenerationLib;

namespace AlgernonsTerrainSampler;

/// <summary>
/// Trimmed-down GenTerra that only keeps the fields and methods needed for sampling terrain height
/// </summary>
public class TerrainSamplerGenTerra : ModStdWorldGen
{
    public struct ThreadLocalTempData
    {
        public double[] LerpedAmplitudes;
        public double[] LerpedThresholds;
    }

    private ICoreServerAPI api;

    // The regions kept of each. A landform map's weights are about 80 KiB a region; forest and shrub maps are small.
    private const int LandformRegionsKept = 512;
    private const int DensityRegionsKept = 1024;

    public RegionCache<LerpedWeightedIndex2DMap> LandformMapByRegion { get; } = new(LandformRegionsKept);
    private readonly RegionCache<IntDataMap2D> forestMapByRegion = new(DensityRegionsKept);
    private readonly RegionCache<IntDataMap2D> shrubMapByRegion = new(DensityRegionsKept);

    public int RegionMapSize { get; private set; }
    public int MapSizeY => this.api.WorldManager.MapSizeY;

    internal IWorldManagerAPI WorldManager => this.api.WorldManager;

    /// <summary>What mods do to this world's land.</summary>
    internal RunningModules Modules { get; private set; } = RunningModules.None;

    /// <summary>The world height the terrain's scale is worked out for: the world's own, or less where a mod has it so.</summary>
    public int TerrainScaleHeight => this.MapSizeY - (this.Modules.Rivers == null ? this.Modules.GenTerra?.LowersWorldBy ?? 0 : 0);

    /// <summary>Whether the game raises dry sea floors in this world.</summary>
    internal bool SeaFloorIsRaised => this.Modules.GenTerra?.LeavesSeaFloor != true;

    public int RegionSize => this.api.WorldManager.RegionSize;
    public int RegionChunkSize { get; private set; }
    public float NoiseScale { get; private set; }
    public int NumberOfOctaves { get; private set; }

    public TerrainSamplerNormalizedSimplexFractalNoise TerrainNoise { get; private set; }
    public SimplexNoise Distort2dOnAxisX { get; private set; }
    public SimplexNoise Distort2dOnAxisZ { get; private set; }

    /// <summary>GenBlockLayers' own noises, which shift where it reads the climate. The game's objects: they do not change.</summary>
    public SimplexNoise ClimateDistortX { get; private set; }
    public SimplexNoise ClimateDistortZ { get; private set; }

    public NormalizedSimplexNoise GeoUpheavalNoise { get; private set; }
    public LandformsWorldProperty Landforms;

    public ThreadLocal<ThreadLocalTempData> TempDataThreadLocal { get; private set; }

    /// <summary>
    /// The game's own map generators. No longer read by the sampler, which keeps its own (<see cref="Maps"/>): the game
    /// uses these from its worldgen thread without a lock.
    /// </summary>
    public GenMaps BasegameGenMaps { get; set; }

    /// <summary>The sampler's own map generators for this world.</summary>
    public GenMapsSubstitutions.SamplerGenMaps Maps => this.maps ??= this.api?.ModLoader.GetModSystem<GenMapsSubstitutions.SamplerGenMaps>();

    private GenMapsSubstitutions.SamplerGenMaps maps;

    /// <summary>
    /// Whether this world's generators have started, so that sampling can give real answers.
    /// False on any world type but "standard", whose generator this reimplements.
    /// </summary>
    public bool IsReady => this.TerrainNoise != null && this.Maps?.IsReady == true;

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;
    public override double ExecuteOrder() => 0;
    public override void StartServerSide(ICoreServerAPI api)
    {
        this.api = api;
        api.Event.InitWorldGenerator(
            () =>
            {
                this.Maps?.Unsettle();   // the first of the sampler's to hear that the generators start
                this.InitWorldGen();
            },
            "standard");
    }

    public void InitWorldGen()
    {
        this.LoadGlobalConfig(this.api);
        this.ForgetRegions();
        Outdate();

        // Every world loads its own: landform thresholds depend on the world height, and mods can patch the asset.
        GenMapsSubstitutions.NoiseLandforms.LoadLandforms(this.api, reload: true);

        this.Landforms = GenMapsSubstitutions.NoiseLandforms.LandformsProperty;

        this.RegionMapSize = (int)Math.Ceiling((double)this.api.WorldManager.MapSizeX / this.api.WorldManager.RegionSize);
        this.RegionChunkSize = this.RegionSize / CHUNK_SIZE;
    }

    /// <summary>
    /// Drops what is kept for each map region. Cleared, not replaced: a world generator started again while the game runs
    /// (<c>/wgen regen</c>) must not dispose what samples in flight are reading.
    /// </summary>
    internal void ForgetRegions()
    {
        this.LandformMapByRegion.Clear();
        this.forestMapByRegion.Clear();
        this.shrubMapByRegion.Clear();
    }

    /// <summary>
    /// Makes the noises of this world's land, which depend on what mods do to it. Called once those are known, as the
    /// world's generators start and before the sampler's maps are ready, so before anything can be sampled.
    /// </summary>
    internal void Shape(RunningModules modules)
    {
        this.Modules = modules;
        GenBlockLayers blockLayers = this.api.ModLoader.GetModSystem<GenBlockLayers>();
        SimplexNoise BlockLayersNoise(int seedOffset) => new([14.0, 9.0, 6.0, 3.0], [0.01, 0.02, 0.04, 0.08], this.api.World.SeaLevel + 20980 + seedOffset);
        this.ClimateDistortX = blockLayers?.distort2dx ?? BlockLayersNoise(0);
        this.ClimateDistortZ = blockLayers?.distort2dz ?? BlockLayersNoise(1);
        this.NoiseScale = Math.Max(1, this.TerrainScaleHeight / 256f);
        this.NumberOfOctaves = TerraGenConfig.GetTerrainOctaveCount(this.TerrainScaleHeight);

        int seed = modules.Rivers?.Seed ?? WorldgenSeed.Of(this.api.WorldManager);

        this.TerrainNoise = TerrainSamplerNormalizedSimplexFractalNoise.FromDefaultOctaves(
            this.NumberOfOctaves, 0.0005 * NewSimplexNoiseLayer.OldToNewFrequency / this.NoiseScale, 0.9, seed);

        SimplexNoise DistortionNoise(long seedOffset) => new(
            amplitudes:  [55, 40, 30, 10],
            frequencies: ScaleAdjustedFrequencies([1/5.0, 1/2.50, 1/1.250, 1/0.65], this.NoiseScale),
            seed: seed + 9876 + seedOffset);

        this.Distort2dOnAxisX = DistortionNoise(0);
        this.Distort2dOnAxisZ = DistortionNoise(2);

        this.GeoUpheavalNoise = new NormalizedSimplexNoise(
            [55, 40, 30, 15, 7, 4],
            ScaleAdjustedFrequencies([1.0/5.5, 1.1/2.75, 1.2/1.375, 1.2/0.715, 1.2/0.45, 1.2/0.25], this.NoiseScale),
            seed + 9876 + 1);

        this.TempDataThreadLocal = new ThreadLocal<ThreadLocalTempData>(() => new ThreadLocalTempData
        {
            LerpedAmplitudes = new double[this.NumberOfOctaves],
            LerpedThresholds = new double[this.NumberOfOctaves]
        });
    }

    public override void Dispose()
    {
        this.TempDataThreadLocal?.Dispose();
        this.TempDataThreadLocal = null;
        this.LandformMapByRegion.Dispose();
        this.forestMapByRegion.Dispose();
        this.shrubMapByRegion.Dispose();
        base.Dispose();
    }

    // Whether the upheaval maps are a mod's, whose values lift the land as they are.
    private bool UpheavalIsPlain => this.Modules.Rivers == null && this.Modules.GenTerra != null && this.Maps?.UpheavalIsModded == true;

    public (VectorXZ terrainDistortion, float heightDistortion, float oceanDistortion) CreateDistortionEffectsForColumn(
        WorldMapCoordinate worldCoordinate,
        BlockInChunkMapCoordinate blockColumnInChunkCoordinate,
        RegionMapCorners upheavalMapCorners,
        RegionMapCorners oceanMapCorners,
        RiverColumn river = default)
    {
        VectorXZ baseDistortion = NewDistortionNoise(worldCoordinate, this.Distort2dOnAxisX, this.Distort2dOnAxisZ);

        VectorXZ terrainDistortion = ApplyIsotropicDistortionThreshold(
                baseDistortion * terrainDistortionMultiplier,
                terrainDistortionThreshold,
                terrainDistortionMultiplier * maxDistortionAmount);

        VectorXZ geoDistortion = ApplyIsotropicDistortionThreshold(
            baseDistortion * geoDistortionMultiplier,
            geoDistortionThreshold,
            geoDistortionMultiplier * maxDistortionAmount);

        float upheavalDistortion = this.UpheavalIsPlain
            ? CalcUpliftDistortion(upheavalMapCorners, blockColumnInChunkCoordinate, CHUNK_SIZE)
            : CalcUpheavalDistortion(
                upheavalMapCorners,
                blockColumnInChunkCoordinate,
                worldCoordinate,
                geoDistortion,
                this.GeoUpheavalNoise,
                CHUNK_SIZE);

        upheavalDistortion *= 1f - river.Valley;

        float oceanDistortion = CalcOceanDistortion(
            oceanMapCorners,
            blockColumnInChunkCoordinate,
            CHUNK_SIZE,
            this.TerrainScaleHeight);

        float heightDistortion = oceanDistortion + upheavalDistortion;

        return (terrainDistortion, heightDistortion, oceanDistortion);
    }

    public TerrainSamplerNormalizedSimplexFractalNoise.ColumnNoise CreateColumnNoise(
        BlockInChunkMapCoordinate blockColumnInChunkCoordinate,
        TerrainOctaves terrainOctaves,
        WorldMapCoordinate columnWorldCoordinate,
        VectorXZ terrainDistortion,
        RiverColumn river = default)
    {
        float chunkBlockDelta = 1.0f / CHUNK_SIZE;
        float blockX = blockColumnInChunkCoordinate.X * chunkBlockDelta;
        float blockZ = blockColumnInChunkCoordinate.Z * chunkBlockDelta;

        ThreadLocalTempData tempData = this.TempDataThreadLocal.Value;
        double[] lerpedAmplitudes = tempData.LerpedAmplitudes;
        double[] lerpedThresholds = tempData.LerpedThresholds;

        for (int i = 0; i < this.NumberOfOctaves; i++)
        {
            lerpedAmplitudes[i] = GameMath.BiLerp(
                terrainOctaves.OctaveNoiseX0[i],
                terrainOctaves.OctaveNoiseX1[i],
                terrainOctaves.OctaveNoiseX2[i],
                terrainOctaves.OctaveNoiseX3[i],
                blockX,
                blockZ);
            lerpedThresholds[i] = GameMath.BiLerp(
                terrainOctaves.OctaveThresholdX0[i],
                terrainOctaves.OctaveThresholdX1[i],
                terrainOctaves.OctaveThresholdX2[i],
                terrainOctaves.OctaveThresholdX3[i],
                blockX,
                blockZ);
            if (river.Valley > 0f)
            {
                lerpedAmplitudes[i] = GameMath.Lerp(lerpedAmplitudes[i], river.Landform.TerrainOctaves[i], river.Valley);
                lerpedThresholds[i] = GameMath.Lerp(lerpedThresholds[i], river.Landform.TerrainOctaveThresholds[i], river.Valley);
            }
        }

        double verticalNoiseRelativeFrequency = 0.5 / TerraGenConfig.terrainNoiseVerticalScale;

        return this.TerrainNoise.ForColumn(
            verticalNoiseRelativeFrequency,
            lerpedAmplitudes,
            lerpedThresholds,
            columnWorldCoordinate.X + terrainDistortion.X,
            columnWorldCoordinate.Z + terrainDistortion.Z);
    }

    public int GetBlockColumnHeight(WorldMapCoordinate worldCoordinate)
    {
        if (this.Maps?.IsReady != true)
            throw new InvalidOperationException("Terrain generators not initialized.");
        if (this.TerrainNoise == null)
            throw new InvalidOperationException("Terrain noise not initialized; only the standard world type can be sampled.");

        if (this.BuiltHeight(worldCoordinate) is { } built)
            return built;

        TerrainGenerationContext context = CreateTerrainGenerationContext(this, worldCoordinate.ToChunk(), includeClimate: true);
        BlockInChunkMapCoordinate blockColumnInChunkCoordinate = worldCoordinate.ToBlockInChunk();
        int baseHeight = this.VanillaHeight(worldCoordinate, blockColumnInChunkCoordinate, context, out RiverColumn river);

        float rainfall = CalculateRainfallFromClimate(
            blockColumnInChunkCoordinate, context, CHUNK_SIZE, baseHeight, worldCoordinate, this.ClimateDistortX, this.ClimateDistortZ);
        if (rainfall >= 0f && this.SeaFloorIsRaised)
            baseHeight = ApplySeaLevelRiseAdjustment(baseHeight, rainfall, TerraGenConfig.seaLevel, river.Landform == null ? 1f : river.SeaFloorKept);

        return baseHeight;
    }

    // The height of vanilla's GenTerra, with what mods change in it and over it, before a dry sea floor is raised.
    private int VanillaHeight(WorldMapCoordinate worldCoordinate, BlockInChunkMapCoordinate blockColumnInChunkCoordinate, TerrainGenerationContext context, out RiverColumn river)
    {
        river = context.Rivers?.At(worldCoordinate.X, worldCoordinate.Z) ?? default;
        (VectorXZ terrainDistortion, float heightDistortion, _) = this.CreateDistortionEffectsForColumn(
            worldCoordinate, blockColumnInChunkCoordinate, context.UpheavalMapCorners, context.OceanMapCorners, river);

        TerrainSamplerNormalizedSimplexFractalNoise.ColumnNoise columnNoise = this.CreateColumnNoise(
            blockColumnInChunkCoordinate, context.TerrainOctaves, worldCoordinate, terrainDistortion, river);

        int height = CalculateColumnHeight(
            blockColumnInChunkCoordinate, context, this.Landforms, columnNoise, heightDistortion, this.MapSizeY, river);
        if (this.Modules.Rivers is { } rivers)
            height = this.InWorld(rivers.Shore(river, worldCoordinate.X, worldCoordinate.Z, height), rivers, worldCoordinate);
        return this.Reshaped(worldCoordinate, height);
    }

    // The height the world ends up with where a mod builds the land in GenTerra's place; null where none does.
    private int? BuiltHeight(WorldMapCoordinate at)
    {
        if (this.Modules.Land is not { } land)
            return null;

        int height = this.Reshaped(at, this.InWorld(land.Height(at.X, at.Z), land, at));
        return land.GameRaisesSeaFloor && this.SeaFloorIsRaised ? this.RaiseSeaFloor(at, height) : height;
    }

    private int Reshaped(WorldMapCoordinate at, int height)
    {
        foreach (IReshapesLand reshaper in this.Modules.Reshapers)
            height = this.InWorld(reshaper.Reshape(at.X, at.Z, height), reshaper, at);
        return height;
    }

    /// <summary>
    /// A height a module has answered, which has to be in the world: one that is not is a fault in the module, and must not
    /// be kept as land.
    /// </summary>
    internal int InWorld(int height, object part, WorldMapCoordinate at)
        => (uint)height < (uint)this.MapSizeY
            ? height
            : throw new InvalidOperationException($"{this.Modules.NameOf(part)} answered the height {height} at {at.X}, {at.Z}, in a world of {this.MapSizeY} blocks.");

    public TerrainColumnSample SampleColumn(WorldMapCoordinate worldCoordinate)
        => this.SampleColumn(worldCoordinate, this.BuiltHeight(worldCoordinate));

    public TerrainColumnSample SampleColumn(WorldMapCoordinate worldCoordinate, int? heightOverride)
        => this.SampleColumn(worldCoordinate, heightOverride, raiseSeaFloor: !heightOverride.HasValue && this.SeaFloorIsRaised);

    /// <summary>
    /// The height a column ends with once GenBlockLayers has raised a dry sea floor, from the height the terrain was
    /// generated at.
    /// </summary>
    internal int RaiseSeaFloor(WorldMapCoordinate worldCoordinate, int height)
    {
        if (height >= TerraGenConfig.seaLevel)
            return height;

        TerrainGenerationContext context = CreateTerrainGenerationContext(this, worldCoordinate.ToChunk(), includeClimate: true);
        float rainfall = CalculateRainfallFromClimate(
            worldCoordinate.ToBlockInChunk(), context, CHUNK_SIZE, height, worldCoordinate, this.ClimateDistortX, this.ClimateDistortZ);
        RiverColumn river = context.Rivers?.At(worldCoordinate.X, worldCoordinate.Z) ?? default;
        return rainfall < 0f ? height : ApplySeaLevelRiseAdjustment(height, rainfall, TerraGenConfig.seaLevel, river.Landform == null ? 1f : river.SeaFloorKept);
    }

    private TerrainColumnSample SampleColumn(WorldMapCoordinate worldCoordinate, int? heightOverride, bool raiseSeaFloor)
    {
        if (this.Maps?.IsReady != true)
            throw new InvalidOperationException("Terrain generators not initialized.");
        if (this.TerrainNoise == null)
            throw new InvalidOperationException("Terrain noise not initialized; only the standard world type can be sampled.");

        SmallChunkMapCoordinate currentChunkCoordinate = worldCoordinate.ToChunk();
        TerrainGenerationContext context = CreateTerrainGenerationContext(this, currentChunkCoordinate, includeClimate: true);
        BlockInChunkMapCoordinate blockColumnInChunkCoordinate = worldCoordinate.ToBlockInChunk();

        int height;
        RiverColumn river = default;
        if (heightOverride.HasValue)
        {
            height = heightOverride.Value;
        }
        else
        {
            height = this.VanillaHeight(worldCoordinate, blockColumnInChunkCoordinate, context, out river);
        }

        float rainfall = CalculateRainfallFromClimate(
            blockColumnInChunkCoordinate, context, CHUNK_SIZE, height, worldCoordinate, this.ClimateDistortX, this.ClimateDistortZ);

        if (raiseSeaFloor && rainfall >= 0f)
            height = ApplySeaLevelRiseAdjustment(height, rainfall, TerraGenConfig.seaLevel, river.Landform == null ? 1f : river.SeaFloorKept);

        int climateColor = SampleClimateColor(
            blockColumnInChunkCoordinate, context, CHUNK_SIZE, worldCoordinate, this.ClimateDistortX, this.ClimateDistortZ);

        this.SampleForestAndShrubDensity(context, currentChunkCoordinate, blockColumnInChunkCoordinate, out float forestDensity, out float shrubDensity);

        return new TerrainColumnSample
        {
            Height = height,
            ClimateColor = climateColor,
            Rainfall = Math.Clamp(rainfall, 0f, 1f),
            Temperature = ((climateColor >> 16) & 0xFF) / 255f,
            ForestDensity = forestDensity,
            ShrubDensity = shrubDensity
        };
    }

    private void SampleForestAndShrubDensity(
        TerrainGenerationContext context,
        SmallChunkMapCoordinate chunkCoordinate,
        BlockInChunkMapCoordinate blockColumnInChunkCoordinate,
        out float forestDensity,
        out float shrubDensity)
    {
        forestDensity = 0f;
        shrubDensity = 0f;

        GenMapsSubstitutions.SamplerGenMaps maps = this.Maps;
        if (maps?.IsReady != true)
            return;

        ChunkInRegionMapCoordinate chunkInRegionCoordinate = chunkCoordinate.ToChunkInRegion(this.RegionChunkSize);
        RegionAtHand region = context.Region;
        if (region.Shrub == null)
        {
            RegionMaps regionMaps = this.MapsOfRegion(chunkCoordinate.ToRegion(this.RegionChunkSize), maps);
            region.Forest = regionMaps.Forest;
            region.Shrub = regionMaps.Shrub;
        }

        forestDensity = SampleDensityMap(region.Forest, chunkInRegionCoordinate, blockColumnInChunkCoordinate);
        shrubDensity = SampleDensityMap(region.Shrub, chunkInRegionCoordinate, blockColumnInChunkCoordinate);
    }

    /// <summary>A map region's maps as the sampler makes them, padded as vanilla's <c>GenMaps.OnMapRegionGen</c> pads its own.</summary>
    internal readonly record struct RegionMaps(IntDataMap2D Climate, IntDataMap2D Upheaval, IntDataMap2D Ocean, IntDataMap2D Landform, IntDataMap2D Forest, IntDataMap2D Shrub);

    /// <summary>
    /// The maps the sampler reads for <paramref name="regionCoordinate"/>, from its caches: for comparing with the maps the
    /// world saved (<c>/terrainsampler mapcheck</c>).
    /// </summary>
    internal RegionMaps MapsOfRegion(RegionMapCoordinate regionCoordinate, GenMapsSubstitutions.SamplerGenMaps maps)
    {
        // Forest and shrubs grow by the climate before it is forced anywhere: vanilla makes their maps first.
        IntDataMap2D unforcedClimate = maps.UnforcedClimateMap(regionCoordinate, this.RegionSize);
        return new RegionMaps(
            maps.ClimateMap(regionCoordinate, this.RegionSize),
            maps.UpheavalMap(regionCoordinate, this.RegionSize),
            maps.OceanMap(regionCoordinate, this.RegionSize),
            maps.LandformMap(regionCoordinate, this.RegionSize),
            this.GetOrCreateClimateDerivedMap(this.forestMapByRegion, regionCoordinate, unforcedClimate, maps.ForestGen, maps.PlantLocks.Forest, TerraGenConfig.forestMapScale,
                map => this.Modules.Paint(RegionMapKind.Forest, map, regionCoordinate.X, regionCoordinate.Z)),
            this.GetOrCreateClimateDerivedMap(this.shrubMapByRegion, regionCoordinate, unforcedClimate, maps.ShrubGen, maps.PlantLocks.Shrub, TerraGenConfig.shrubMapScale,
                map => this.Modules.Paint(RegionMapKind.Shrubs, map, regionCoordinate.X, regionCoordinate.Z)));
    }

    /// <summary>One of a region's maps, for a module.</summary>
    internal IntDataMap2D MapOfRegion(RegionMapKind kind, RegionMapCoordinate region)
    {
        GenMapsSubstitutions.SamplerGenMaps maps = this.Maps;
        if (maps is not { IsReady: true, IsSettled: true })
            throw new InvalidOperationException("The world's maps are not there yet: they are once every world generator has started.");

        return kind switch
        {
            RegionMapKind.Climate => maps.ClimateMap(region, this.RegionSize),
            RegionMapKind.Upheaval => maps.UpheavalMap(region, this.RegionSize),
            RegionMapKind.Ocean => maps.OceanMap(region, this.RegionSize),
            RegionMapKind.Landform => maps.LandformMap(region, this.RegionSize),
            RegionMapKind.Forest => this.MapsOfRegion(region, maps).Forest,
            RegionMapKind.Shrubs => this.MapsOfRegion(region, maps).Shrub,
            _ => maps.Rocks?.ProvinceMap(region.X, region.Z) ?? throw new InvalidOperationException("This world has no rock strata the sampler knows: " + maps.NoRocksReason),
        };
    }

    private IntDataMap2D GetOrCreateClimateDerivedMap(
        RegionCache<IntDataMap2D> cache,
        RegionMapCoordinate regionCoordinate,
        IntDataMap2D climateMap,
        MapLayerBase generator,
        object generatorLock,
        int scale,
        System.Action<IntDataMap2D> finish)
    {
        return cache.GetOrAdd(regionCoordinate.X, regionCoordinate.Z, () =>
        {
            IntDataMap2D outputMap = new();
            int size = this.RegionSize / scale;
            outputMap.Size = size + 1;
            outputMap.BottomRightPadding = 1;

            lock (generatorLock ?? generator)
            lock (generator)
            {
                generator.SetInputMap(climateMap, outputMap);
                outputMap.Data = generator.GenLayer(regionCoordinate.X * size, regionCoordinate.Z * size, size + 1, size + 1);
            }

            finish(outputMap);
            return outputMap;
        });
    }

    private float SampleDensityMap(
        IntDataMap2D map,
        ChunkInRegionMapCoordinate chunkInRegionCoordinate,
        BlockInChunkMapCoordinate blockColumnInChunkCoordinate)
    {
        float factor = (float)map.InnerSize / this.RegionChunkSize;
        int upLeft = map.GetUnpaddedInt((int)(chunkInRegionCoordinate.X * factor), (int)(chunkInRegionCoordinate.Z * factor));
        int upRight = map.GetUnpaddedInt((int)((chunkInRegionCoordinate.X * factor) + factor), (int)(chunkInRegionCoordinate.Z * factor));
        int botLeft = map.GetUnpaddedInt((int)(chunkInRegionCoordinate.X * factor), (int)((chunkInRegionCoordinate.Z * factor) + factor));
        int botRight = map.GetUnpaddedInt((int)((chunkInRegionCoordinate.X * factor) + factor), (int)((chunkInRegionCoordinate.Z * factor) + factor));

        return GameMath.BiLerp(
            upLeft,
            upRight,
            botLeft,
            botRight,
            blockColumnInChunkCoordinate.X / (float)CHUNK_SIZE,
            blockColumnInChunkCoordinate.Z / (float)CHUNK_SIZE) / 255f;
    }
}
