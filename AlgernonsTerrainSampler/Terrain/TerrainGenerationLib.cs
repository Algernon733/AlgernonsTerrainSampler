using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.ServerMods;
using Vintagestory.ServerMods.NoObf;
using static AlgernonsTerrainSampler.Mapping;

namespace AlgernonsTerrainSampler.Terrain;

public static class TerrainGenerationLib
{
    // What a thread has at hand of the chunks and regions it samples. A new world generator makes all of it out of date,
    // while other threads may be sampling: each drops its own when it next asks (Outdate).
    private sealed class AtHand(int made)
    {
        public readonly int Made = made;
        public readonly Dictionary<(int ChunkX, int ChunkZ, bool IncludeClimate), TerrainGenerationContext> Chunks = [];
        public readonly Dictionary<(int X, int Z), RegionAtHand> Regions = [];
    }

    /// <summary>A map region's maps, found once for all of its chunks a thread samples: finding one makes a key and more each time.</summary>
    internal sealed class RegionAtHand
    {
        public IntDataMap2D Landforms, Upheaval, Ocean, Climate, Forest, Shrub;
        public LerpedWeightedIndex2DMap LandLerpMap;
    }

    [ThreadStatic] private static AtHand atHand;
    private static int generation;

    private const int MaxContextCacheSize = 256;

    // A tile's row crosses 17 regions at most, at the coarsest step.
    private const int MaxRegionsAtHand = 48;

    /// <summary>Has every thread drop the chunks and regions it has at hand before it samples again.</summary>
    public static void Outdate() => Interlocked.Increment(ref generation);

    public const double terrainDistortionMultiplier = 4.0;
    public const double terrainDistortionThreshold = 40.0;
    public const double geoDistortionMultiplier = 10.0;
    public const double geoDistortionThreshold = 10.0;
    public const double maxDistortionAmount = (55 + 40 + 30 + 10) * SimplexNoiseOctave.MAX_VALUE_2D_WARP;

    public struct VectorXZ
    {
        public double X, Z;
        public static VectorXZ operator *(VectorXZ a, double b) => new() { X = a.X * b, Z = a.Z * b };
    }

    public static double[] ScaleAdjustedFrequencies(double[] frequencies, float horizontalScale)
    {
        for (int i = 0; i < frequencies.Length; i++)
            frequencies[i] /= horizontalScale;

        return frequencies;
    }

    public static VectorXZ NewDistortionNoise(WorldMapCoordinate worldCoordinate, SimplexNoise distortion2dOnAxisX, SimplexNoise distortion2dOnAxisZ)
    {
        double noiseX = worldCoordinate.X / 400.0;
        double noiseZ = worldCoordinate.Z / 400.0;
        SimplexNoise.NoiseFairWarpVector(distortion2dOnAxisX, distortion2dOnAxisZ, noiseX, noiseZ, out double distortionForPosX, out double distortionForPosZ);

        return new VectorXZ { X = distortionForPosX, Z = distortionForPosZ };
    }

    public static float CalcOceanDistortion(
        RegionMapCorners oceanMapCorners,
        BlockInChunkMapCoordinate blockColumnInChunkCoordinate,
        int chunkSize,
        int terrainScaleHeight)
    {
        float oceanicityFactor = (float)(terrainScaleHeight / 256) * 0.33333f;
        float chunkBlockDelta = 1.0f / chunkSize;
        return oceanicityFactor * oceanMapCorners.BiLerp(
            blockColumnInChunkCoordinate.X * chunkBlockDelta,
            blockColumnInChunkCoordinate.Z * chunkBlockDelta);
    }

    public static float CalcUpheavalDistortion(
        RegionMapCorners upheavalMapCorners,
        BlockInChunkMapCoordinate blockColumnInChunkCoordinate,
        WorldMapCoordinate worldCoordinate,
        VectorXZ geoDistortion,
        NormalizedSimplexNoise geoUpheavalNoise,
        int chunkSize)
    {
        float chunkBlockDelta = 1.0f / chunkSize;
        float upheavalStrength = upheavalMapCorners.BiLerp(
            blockColumnInChunkCoordinate.X * chunkBlockDelta,
            blockColumnInChunkCoordinate.Z * chunkBlockDelta);

        float upheavalNoiseValue = (float)geoUpheavalNoise.Noise((worldCoordinate.X + geoDistortion.X) / 400.0,
                                                                 (worldCoordinate.Z + geoDistortion.Z) / 400.0) * 0.9f;
        float upheavalMultiplier = Math.Min(0, 0.5f - upheavalNoiseValue);

        return upheavalStrength * upheavalMultiplier;
    }

    /// <summary>Terra Prety's uplift, in blocks and never above zero, which it adds as it is (see <see cref="TerraPretyCompatibility"/>).</summary>
    public static float CalcUpliftDistortion(RegionMapCorners upliftMapCorners, BlockInChunkMapCoordinate blockColumnInChunkCoordinate, int chunkSize)
    {
        float chunkBlockDelta = 1.0f / chunkSize;
        return upliftMapCorners.BiLerp(
            blockColumnInChunkCoordinate.X * chunkBlockDelta,
            blockColumnInChunkCoordinate.Z * chunkBlockDelta);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double FindNoiseSignAtHeight(
        TerrainSamplerNormalizedSimplexFractalNoise.ColumnNoise columnNoise,
        int posY,
        double threshold)
    {
        if (threshold >= columnNoise.BoundMax)
            return double.NegativeInfinity;

        if (threshold <= columnNoise.BoundMin)
            return double.PositiveInfinity;

        return columnNoise.NoiseSign(posY, -NormalizedSimplexNoise.NoiseValueCurveInverse(threshold));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StartSampleDisplacedYThreshold(float distortedPosY, int mapSizeYminus2, out int yBase, out float ySlide)
    {
        int distortedPosYBase = (int)Math.Floor(distortedPosY);
        yBase = GameMath.Clamp(distortedPosYBase, 0, mapSizeYminus2);
        ySlide = distortedPosY - distortedPosYBase;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ContinueSampleDisplacedYThreshold(int yBase, float ySlide, float[] thresholds)
        => GameMath.Lerp(thresholds[yBase], thresholds[yBase + 1], ySlide);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double SumLandformThresholdAt(
        int distortedPosYBase,
        float distortedPosYSlide,
        ReadOnlySpan<WeightedIndex> columnWeightedIndices,
        LandformsWorldProperty worldLandforms)
    {
        double threshold = 0;
        for (int i = 0; i < columnWeightedIndices.Length; i++)
        {
            float weight = columnWeightedIndices[i].Weight;
            if (weight != 0f)
            {
                float[] thresholds = worldLandforms.LandFormsByIndex[columnWeightedIndices[i].Index].TerrainYThresholds;
                threshold += ContinueSampleDisplacedYThreshold(distortedPosYBase, distortedPosYSlide, thresholds) * weight;
            }
        }

        return threshold;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double CalcGeoUpheavalTaper(
        double posY, double distY, double taperThreshold, double geoUpheavalAmplitude, double mapSizeY)
    {
        const double AMPLITUDE_MODIFIER = 40.0;
        if (posY > taperThreshold && distY < -2)
        {
            double upheavalAmount = GameMath.Clamp(-distY, posY - mapSizeY, posY);
            double ceilingDelta = posY - taperThreshold;

            return ceilingDelta * upheavalAmount / (AMPLITUDE_MODIFIER * geoUpheavalAmplitude);
        }

        return 0;
    }

    public static VectorXZ ApplyIsotropicDistortionThreshold(VectorXZ distortion, double threshold, double maximum)
    {
        double distortionMagnitudeSquared = (distortion.X * distortion.X) + (distortion.Z * distortion.Z);
        double thresholdSquared = threshold * threshold;
        if (distortionMagnitudeSquared <= thresholdSquared)
        {
            distortion.X = distortion.Z = 0;
        }
        else
        {
            double baseCurve = (distortionMagnitudeSquared - thresholdSquared) / distortionMagnitudeSquared;
            double maximumSquared = maximum * maximum;
            double baseCurveReciprocalAtMaximum = maximumSquared / (maximumSquared - thresholdSquared);
            double slide = baseCurve * baseCurveReciprocalAtMaximum;

            slide *= slide;

            double expectedOutputMaximum = maximum - threshold;
            double forceDown = slide * (expectedOutputMaximum / maximum);

            distortion *= forceDown;
        }

        return distortion;
    }

    public static LerpedWeightedIndex2DMap GetOrLoadLerpedLandformMap(
        IntDataMap2D landformMap,
        int regionX,
        int regionZ,
        RegionCache<LerpedWeightedIndex2DMap> LandformMapByRegion)
    {
        return LandformMapByRegion.GetOrAdd(regionX, regionZ, () => new LerpedWeightedIndex2DMap(
            landformMap.Data,
            landformMap.Size,
            TerraGenConfig.landFormSmoothingRadius,
            landformMap.TopLeftPadding,
            landformMap.BottomRightPadding));
    }

    public static int CalculateColumnHeight(
        BlockInChunkMapCoordinate blockColumnInChunkCoordinate,
        TerrainGenerationContext context,
        LandformsWorldProperty worldLandforms,
        TerrainSamplerNormalizedSimplexFractalNoise.ColumnNoise columnNoise,
        float heightDistortion,
        int mapSizeY,
        Modules.RiverColumn river = default)
    {
        int columnHeight = 0;
        int taperThreshold = (int)(mapSizeY * 0.9f);
        double geoUpheavalAmplitude = 255;

        float chunkPixelBlockStep = context.ChunkPixelSize * context.ChunkBlockDelta;

        ReadOnlySpan<WeightedIndex> columnWeightedIndices = LandformWeights.At(
            context.LandLerpMap,
            context.RegionMapChunkStartCoordinate.X + (blockColumnInChunkCoordinate.X * chunkPixelBlockStep),
            context.RegionMapChunkStartCoordinate.Z + (blockColumnInChunkCoordinate.Z * chunkPixelBlockStep));

        for (int posY = 1; posY < mapSizeY - 1; posY++)
        {
            StartSampleDisplacedYThreshold(
                posY + heightDistortion,
                mapSizeY - 2,
                out int distortedPosYBase,
                out float distortedPosYSlide);

            double threshold = SumLandformThresholdAt(distortedPosYBase, distortedPosYSlide, columnWeightedIndices, worldLandforms);
            if (river.Valley > 0f)
            {
                threshold = (threshold * (1f - river.Valley))
                    + (ContinueSampleDisplacedYThreshold(distortedPosYBase, distortedPosYSlide, river.Landform.TerrainYThresholds) * river.Valley);
            }

            double geoUpheavalTaper = CalcGeoUpheavalTaper(posY, heightDistortion, taperThreshold, geoUpheavalAmplitude, mapSizeY);
            threshold += geoUpheavalTaper;

            // GenTerra ends the column at the first height that can only be air, whatever its landform says further up. With
            // Terra Prety that is not a detail: the top 64 blocks of its thresholds are zero, which is solid.
            if (!(threshold < columnNoise.BoundMax))
                break;

            double noiseSign = FindNoiseSignAtHeight(columnNoise, posY, threshold);

            if (noiseSign > 0 && !river.IsChannel(posY))
                columnHeight = posY;
        }

        return columnHeight;
    }

    /// <summary>
    /// The climate map at a column, as GenBlockLayers looks it up: up to 32 blocks away from the column, by a noise, and in
    /// the map's own cell there, which can be one beside the chunk's.
    /// </summary>
    public static int SampleClimateColor(
        BlockInChunkMapCoordinate blockColumnInChunkCoordinate,
        TerrainGenerationContext context,
        int chunkSize,
        WorldMapCoordinate worldCoordinate,
        SimplexNoise distort2dOnAxisX,
        SimplexNoise distort2dOnAxisZ)
    {
        if (context.ClimateMapCorners.IsEmpty)
            return 0;

        float distortionX = (float)distort2dOnAxisX.Noise(worldCoordinate.X, worldCoordinate.Z);
        float distortionZ = (float)distort2dOnAxisZ.Noise(worldCoordinate.X, worldCoordinate.Z);
        float pixels = context.ClimatePixelsPerChunk;
        return context.ClimateMap.GetUnpaddedColorLerped(
            (context.ChunkInRegion.X * pixels) + (pixels * (blockColumnInChunkCoordinate.X + distortionX) / chunkSize),
            (context.ChunkInRegion.Z * pixels) + (pixels * (blockColumnInChunkCoordinate.Z + distortionZ) / chunkSize));
    }

    public static float CalculateRainfallFromClimate(
        BlockInChunkMapCoordinate blockColumnInChunkCoordinate,
        TerrainGenerationContext context,
        int chunkSize,
        int terrainHeight,
        WorldMapCoordinate worldCoordinate,
        SimplexNoise distort2dOnAxisX,
        SimplexNoise distort2dOnAxisZ)
    {
        if (context.ClimateMapCorners.IsEmpty)
            return -1f;

        int climate = SampleClimateColor(blockColumnInChunkCoordinate, context, chunkSize, worldCoordinate, distort2dOnAxisX, distort2dOnAxisZ);
        int distortionForY = (int)(distort2dOnAxisX.Noise(worldCoordinate.X, worldCoordinate.Z) / 5.0);

        // GenBlockLayers asks at the top of the rain height map, which over the sea is the water and not the sea floor. The
        // game's own method is called, so that a mod that changes it is followed.
        int surface = Math.Max(terrainHeight, TerraGenConfig.seaLevel - 1);
        return Climate.GetRainFall((climate >> 8) & 255, surface + distortionForY) / 255f;
    }

    public static int ApplySeaLevelRiseAdjustment(int baseHeight, float rainfall, int seaLevel, float kept = 1f)
    {
        if (baseHeight < seaLevel)
        {
            int sealevelrise = (int)Math.Min(Math.Max(0f, (0.5f - rainfall) * 40f) * kept, seaLevel - baseHeight);
            return Math.Max(baseHeight + sealevelrise - 1, baseHeight);
        }

        return baseHeight;
    }

    public struct TerrainGenerationContext
    {
        public MapCoordinateFloat RegionMapChunkStartCoordinate;
        public float ChunkPixelSize;
        public float ChunkBlockDelta;
        public RegionMapCorners UpheavalMapCorners;
        public RegionMapCorners OceanMapCorners;
        public RegionMapCorners ClimateMapCorners;
        public IntDataMap2D ClimateMap;
        public float ClimatePixelsPerChunk;
        public ChunkInRegionMapCoordinate ChunkInRegion;
        public LerpedWeightedIndex2DMap LandLerpMap;
        public TerrainOctaves TerrainOctaves;

        internal RegionAtHand Region;

        /// <summary>The rivers near the chunk, or null in a world without a river mod.</summary>
        public Modules.IRiversOfChunk Rivers;
    }

    // Padding numbers are hardcoded in, so they can get mismatched from basegame
    // One time one of them was incorrect in the basegame, then they fixed it which misaligned this
    // One day they might be moved to TerraGenConfig where they belong
    public static TerrainGenerationContext CreateTerrainGenerationContext(
        TerrainSamplerGenTerra genTerra,
        SmallChunkMapCoordinate currentChunkCoordinate,
        bool includeClimate = false)
    {
        int now = Volatile.Read(ref generation);
        if (atHand == null || atHand.Made != now)
            atHand = new AtHand(now);

        Dictionary<(int ChunkX, int ChunkZ, bool IncludeClimate), TerrainGenerationContext> cache = atHand.Chunks;
        (int X, int Z, bool includeClimate) cacheKey = (currentChunkCoordinate.X, currentChunkCoordinate.Z, includeClimate);

        if (cache.TryGetValue(cacheKey, out TerrainGenerationContext cachedContext))
            return cachedContext;

        int regionChunkSize = genTerra.RegionChunkSize;
        int regionSize = genTerra.RegionSize;
        GenMapsSubstitutions.SamplerGenMaps maps = genTerra.Maps;

        ChunkInRegionMapCoordinate chunkInRegionCoordinate = currentChunkCoordinate.ToChunkInRegion(regionChunkSize);
        RegionMapCoordinate regionCoordinate = currentChunkCoordinate.ToRegion(regionChunkSize);

        RegionMapCorners CornersOf(IntDataMap2D regionMap) => new(regionMap, regionChunkSize, chunkInRegionCoordinate);

        Dictionary<(int X, int Z), RegionAtHand> regions = atHand.Regions;
        if (!regions.TryGetValue((regionCoordinate.X, regionCoordinate.Z), out RegionAtHand region))
        {
            IntDataMap2D landforms = maps.LandformsBuiltFrom(regionCoordinate, regionSize);
            region = new RegionAtHand
            {
                Landforms = landforms,
                Upheaval = maps.UpheavalMap(regionCoordinate, regionSize),
                Ocean = maps.OceanMap(regionCoordinate, regionSize),
                LandLerpMap = GetOrLoadLerpedLandformMap(landforms, regionCoordinate.X, regionCoordinate.Z, genTerra.LandformMapByRegion)
            };
            if (regions.Count >= MaxRegionsAtHand)
                regions.Clear();
            regions[(regionCoordinate.X, regionCoordinate.Z)] = region;
        }

        IntDataMap2D regionLandformsMap = region.Landforms;
        RegionMapCorners upheavalMapCorners = CornersOf(region.Upheaval);
        RegionMapCorners oceanMapCorners = CornersOf(region.Ocean);
        IntDataMap2D climateMap = includeClimate ? region.Climate ??= maps.ClimateMap(regionCoordinate, regionSize) : null;
        RegionMapCorners climateMapCorners = CornersOf(climateMap);

        LerpedWeightedIndex2DMap landLerpMap = region.LandLerpMap;

        float chunkPixelSize = regionLandformsMap.InnerSize / regionChunkSize;
        float chunkBlockDelta = 1.0f / CHUNK_SIZE;

        MapCoordinateFloat regionMapChunkStartCoordinate = chunkInRegionCoordinate.ScaleTo(chunkPixelSize);

        TerrainOctaves terrainOctaves = new(landLerpMap, chunkPixelSize, regionMapChunkStartCoordinate, genTerra.NumberOfOctaves, genTerra.Landforms);

        TerrainGenerationContext result = new()
        {
            RegionMapChunkStartCoordinate = regionMapChunkStartCoordinate,
            ChunkPixelSize = chunkPixelSize,
            ChunkBlockDelta = chunkBlockDelta,
            UpheavalMapCorners = upheavalMapCorners,
            OceanMapCorners = oceanMapCorners,
            ClimateMapCorners = climateMapCorners,
            ClimateMap = climateMap,
            ClimatePixelsPerChunk = climateMap == null ? 0f : (float)climateMap.InnerSize / regionChunkSize,
            ChunkInRegion = chunkInRegionCoordinate,
            LandLerpMap = landLerpMap,
            TerrainOctaves = terrainOctaves,
            Region = region,
            Rivers = genTerra.Modules.Rivers?.ForChunk(currentChunkCoordinate.X, currentChunkCoordinate.Z)
        };

        if (cache.Count >= MaxContextCacheSize)
            cache.Clear();
        cache[cacheKey] = result;

        return result;
    }
}
