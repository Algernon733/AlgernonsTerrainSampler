#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;

namespace AlgernonsTerrainSampler.Modules;

/// <summary>
/// Compares what the sampler answers with the chunks the world has generated: the test that a mod is followed rightly.
/// Behind <c>/terrainsampler heightcheck</c> and the headless check in <c>tools/worldcheck</c>.
/// </summary>
public static class WorldCheck
{
    /// <summary>How the heights of some chunks compare. An error is the sampled height less the world's.</summary>
    public sealed record Heights
    {
        public int Chunks { get; init; }

        public int Columns { get; init; }

        /// <summary>Columns left out, because a cave has taken their ground away.</summary>
        public int Opened { get; init; }

        public int Exact { get; init; }

        public int WithinOne { get; init; }

        public int WithinThree { get; init; }

        public int Worst { get; init; }

        /// <summary>The error, whichever way it goes, on average.</summary>
        public double Mean { get; init; }

        /// <summary>The error on average, too high against too low: 1 when every column is one too high.</summary>
        public double Bias { get; init; }

        public (int X, int Z) WorstAt { get; init; }

        /// <summary>
        /// A module is good from 995 of 1,000 columns within a block, as many too high as too low. A block everywhere is not:
        /// that is another idea of what the height is.
        /// </summary>
        public bool Good => this.Columns > 0 && this.WithinOne >= this.Columns * 0.995 && Math.Abs(this.Bias) < 0.5;

        public override string ToString() => this.Columns == 0
            ? "no generated chunks to compare with"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{this.Chunks} chunks, {this.Columns} columns{(this.Opened == 0 ? "" : $" and {this.Opened} opened by caves")}: {100.0 * this.Exact / this.Columns:F2} % exact, {100.0 * this.WithinOne / this.Columns:F2} % within 1 block, {100.0 * this.WithinThree / this.Columns:F2} % within 3; mean error {this.Mean:F3}, bias {this.Bias:F3}, worst {this.Worst} at {this.WorstAt.X}, {this.WorstAt.Z}");
    }

    /// <summary>The heights of these chunk columns, those of them that are generated, against <paramref name="sampled"/>. On the main thread.</summary>
    /// <param name="opened">Whether a cave has taken the ground of a column away, for whoever knows; those are not counted.</param>
    public static Heights CompareHeights(ICoreServerAPI api, System.Func<int, int, int> sampled, IEnumerable<(int X, int Z)> chunks, System.Func<int, int, bool>? opened = null)
    {
        const int Size = Mapping.CHUNK_SIZE;
        int seen = 0, columns = 0, open = 0, exact = 0, one = 0, three = 0, worst = 0;
        long sum = 0, signed = 0;
        (int X, int Z) worstAt = default;
        foreach ((int cx, int cz) in chunks)
        {
            if (api.WorldManager.GetMapChunk(cx, cz) is not { WorldGenTerrainHeightMap: { } heights } chunk || chunk.CurrentPass < EnumWorldGenPass.Vegetation)
                continue;

            seen++;
            for (int at = 0; at < Size * Size; at++)
            {
                int x = (cx * Size) + (at % Size), z = (cz * Size) + (at / Size);
                if (opened?.Invoke(x, z) == true)
                {
                    open++;
                    continue;
                }

                int error = sampled(x, z) - heights[at], off = Math.Abs(error);
                columns++;
                sum += off;
                signed += error;
                exact += off == 0 ? 1 : 0;
                one += off <= 1 ? 1 : 0;
                three += off <= 3 ? 1 : 0;
                if (off > worst)
                    (worst, worstAt) = (off, (x, z));
            }
        }

        return new Heights
        {
            Chunks = seen,
            Columns = columns,
            Opened = open,
            Exact = exact,
            WithinOne = one,
            WithinThree = three,
            Worst = worst,
            Mean = columns == 0 ? 0 : (double)sum / columns,
            Bias = columns == 0 ? 0 : (double)signed / columns,
            WorstAt = worstAt,
        };
    }

    /// <summary>How the rock at the top of some chunks compares.</summary>
    public sealed record Rocks
    {
        public int Columns { get; init; }

        public int Right { get; init; }

        /// <summary>One that is wrong, in words.</summary>
        public string? WrongAt { get; init; }

        /// <summary>99 of 100 right, or none to compare: a world may have no strata.</summary>
        public bool Good => this.Right >= this.Columns * 0.99;

        public override string ToString() => this.Columns == 0
            ? "no chunks that say their top rock"
            : string.Create(CultureInfo.InvariantCulture, $"{100.0 * this.Right / this.Columns:F2} % right of {this.Columns}{(this.WrongAt == null ? "" : "; for one, " + this.WrongAt)}");
    }

    /// <summary>The top rock of these chunk columns, those of them that are generated, against <paramref name="sampled"/>. On the main thread.</summary>
    public static Rocks CompareRocks(ICoreServerAPI api, System.Func<int, int, string> sampled, IEnumerable<(int X, int Z)> chunks)
    {
        const int Size = Mapping.CHUNK_SIZE;
        int columns = 0, right = 0;
        string? wrong = null;
        foreach ((int cx, int cz) in chunks)
        {
            if (api.WorldManager.GetMapChunk(cx, cz) is not { TopRockIdMap: { } rocks } chunk || chunk.CurrentPass < EnumWorldGenPass.Vegetation)
                continue;

            for (int at = 0; at < Size * Size; at++)
            {
                if (rocks[at] <= 0)
                    continue;

                int x = (cx * Size) + (at % Size), z = (cz * Size) + (at / Size);
                string there = api.World.Blocks[rocks[at]].Code?.ToString() ?? "", answer = sampled(x, z);
                columns++;
                if (answer == there)
                    right++;
                else
                    wrong ??= string.Create(CultureInfo.InvariantCulture, $"{answer} for {there} at {x}, {z}");
            }
        }

        return new Rocks { Columns = columns, Right = right, WrongAt = wrong };
    }

    /// <summary>How one kind of region map compares: the sampler's against the world's own, value by value.</summary>
    public sealed record Map
    {
        public required string Kind { get; init; }

        public int Regions { get; init; }

        /// <summary>How many of the regions have the very same map.</summary>
        public int Same { get; init; }

        public int Values { get; init; }

        public int Differ { get; init; }

        /// <summary>Where the values that differ lie, as the corners of the rectangle round them, in blocks; both 0, 0 with none.</summary>
        public ((int X, int Z) From, (int X, int Z) To) Where { get; init; }

        /// <summary>The first that differs: the sampler's value, and the world's.</summary>
        public (int Ours, int World) First { get; init; }

        public bool Good => this.Differ == 0;
    }

    /// <summary>Every map the sampler reads of these map regions, those of them that are generated. On the main thread.</summary>
    public static IReadOnlyList<Map> CompareMaps(ICoreServerAPI api, IEnumerable<(int X, int Z)> regions)
    {
        TerrainSamplerGenTerra genTerra = api.ModLoader.GetModSystem<TerrainSamplerGenTerra>();
        (string Kind, System.Func<TerrainSamplerGenTerra.RegionMaps, IntDataMap2D?> Ours, System.Func<IMapRegion, IntDataMap2D?> World)[] kinds =
        [
            ("climate", ours => ours.Climate, region => region.ClimateMap),
            ("upheaval", ours => ours.Upheaval, region => region.UpheavelMap),
            ("ocean", ours => ours.Ocean, region => region.OceanMap),
            ("landform", ours => ours.Landform, region => region.LandformMap),
            ("forest", ours => ours.Forest, region => region.ForestMap),
            ("shrubs", ours => ours.Shrub, region => region.ShrubMap),
        ];
        int seen = 0;
        int[] same = new int[kinds.Length], values = new int[kinds.Length], differ = new int[kinds.Length];
        var where = new ((int X, int Z) From, (int X, int Z) To)[kinds.Length];
        var first = new (int Ours, int World)[kinds.Length];
        int regionSize = api.WorldManager.RegionSize;
        foreach ((int rx, int rz) in regions.Distinct())
        {
            if (api.WorldManager.GetMapRegion(rx, rz) is not { } region)
                continue;

            seen++;
            TerrainSamplerGenTerra.RegionMaps maps = genTerra.MapsOfRegion(new RegionMapCoordinate(rx, rz), genTerra.Maps);
            for (int i = 0; i < kinds.Length; i++)
            {
                IntDataMap2D? theirMap = kinds[i].World(region);
                int[] ours = kinds[i].Ours(maps)?.Data ?? [], theirs = theirMap?.Data ?? [];
                int length = Math.Max(ours.Length, theirs.Length), off = ours.Length == theirs.Length ? 0 : length;
                for (int at = 0; theirMap is { InnerSize: > 0 } && ours.Length == theirs.Length && at < length; at++)
                {
                    if (ours[at] == theirs[at])
                        continue;

                    // A map's first columns and rows are its neighbour's (the padding), and one of its values is several blocks.
                    int blocks = regionSize / theirMap.InnerSize;
                    int x = (rx * regionSize) + (((at % theirMap.Size) - theirMap.TopLeftPadding) * blocks);
                    int z = (rz * regionSize) + (((at / theirMap.Size) - theirMap.TopLeftPadding) * blocks);
                    if (differ[i] + off == 0)
                        (where[i], first[i]) = (((x, z), (x + blocks, z + blocks)), (ours[at], theirs[at]));

                    where[i] = ((Math.Min(where[i].From.X, x), Math.Min(where[i].From.Z, z)), (Math.Max(where[i].To.X, x + blocks), Math.Max(where[i].To.Z, z + blocks)));
                    off++;
                }

                values[i] += length;
                differ[i] += off;
                same[i] += off == 0 ? 1 : 0;
            }
        }

        return [.. kinds.Select((kind, i) => new Map { Kind = kind.Kind, Regions = seen, Same = same[i], Values = values[i], Differ = differ[i], Where = where[i], First = first[i] })];
    }

    /// <summary>The chunk columns within <paramref name="radius"/> of one.</summary>
    public static IEnumerable<(int X, int Z)> Around(int chunkX, int chunkZ, int radius)
        => from z in Enumerable.Range(chunkZ - radius, (2 * radius) + 1)
           from x in Enumerable.Range(chunkX - radius, (2 * radius) + 1)
           select (x, z);
}
