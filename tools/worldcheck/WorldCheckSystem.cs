using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AlgernonsTerrainSampler;
using AlgernonsTerrainSampler.Modules;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace SamplerWorldCheck;

/// <summary>
/// On a server with no players: has four squares of chunks made, compares the sampler with every column of them, runs each
/// module past the rules, and stops the server. What it finds goes to the log, marked <c>[worldcheck]</c>.
/// </summary>
/// <remarks>
/// <c>SAMPLER_WORLDCHECK_DUMP=file</c> writes the sampler's answers for a spread of columns as well, all of each, one line a
/// column: two builds of the sampler that should not differ are compared by it.
/// </remarks>
public sealed class WorldCheckSystem : ModSystem
{
    private const int TimeoutMs = 10 * 60 * 1000;

    // In chunks from the middle of the map, far enough apart for each to have another landform and climate.
    private static readonly (string Name, int X, int Z)[] Squares = [("middle", 0, 0), ("east", 80, 0), ("south", 0, 80), ("north-west", -80, -80)];

    private ICoreServerAPI api = null!;
    private (string Name, (int X, int Z)[] Chunks)[] squares = [];
    private long started;
    private long listener;

    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI api)
    {
        this.api = api;
        api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, this.Begin);
    }

    private void Log(string line) => this.api.Logger.Notification("[worldcheck] {0}", line);

    private void Begin()
    {
        IWorldManagerAPI world = this.api.WorldManager;
        int radius = int.TryParse(Environment.GetEnvironmentVariable("SAMPLER_WORLDCHECK_RADIUS"), CultureInfo.InvariantCulture, out int asked) ? asked : 2;
        // Read from the running game: the constant is the version this was built against.
        object? game = typeof(GameVersion).GetField(nameof(GameVersion.OverallVersion))?.GetValue(null);
        this.Log(string.Create(CultureInfo.InvariantCulture, $"game {game}, seed {world.Seed}, map {world.MapSizeX} x {world.MapSizeY} x {world.MapSizeZ}, sampler {this.api.ModLoader.GetMod("algernonsterrainsampler").Info.Version}"));
        int middleX = world.MapSizeX / 2 / GlobalConstants.ChunkSize, middleZ = world.MapSizeZ / 2 / GlobalConstants.ChunkSize;
        this.squares = [.. Squares.Select(square => (square.Name, WorldCheck.Around(middleX + square.X, middleZ + square.Z, radius).ToArray()))];
        foreach ((int x, int z) in this.squares.SelectMany(square => square.Chunks))
            world.LoadChunkColumnPriority(x, z, new ChunkLoadOptions { KeepLoaded = true });

        this.started = Environment.TickCount64;
        this.listener = this.api.Event.RegisterGameTickListener(_ => this.Poll(), 500);
    }

    private void Poll()
    {
        (int X, int Z)[] all = [.. this.squares.SelectMany(square => square.Chunks)];
        int done = all.Count(chunk => this.api.WorldManager.GetMapChunk(chunk.X, chunk.Z)?.CurrentPass == EnumWorldGenPass.Done);
        bool late = Environment.TickCount64 - this.started > TimeoutMs;
        if (done < all.Length && !late)
            return;

        this.api.Event.UnregisterGameTickListener(this.listener);
        this.Log(string.Create(CultureInfo.InvariantCulture, $"{done} of {all.Length} chunk columns made in {(Environment.TickCount64 - this.started) / 1000} s{(late ? ", which is all there was time for" : "")}"));
        try
        {
            this.Compare();
        }
        catch (Exception ex)
        {
            this.Log($"FAILED: {ex}");
        }

        this.api.Server.ShutDown();
    }

    private void Compare()
    {
        TerrainSamplerMod sampler = this.api.ModLoader.GetModSystem<TerrainSamplerMod>();
        bool good = true;
        TerrainModules modules = this.api.ModLoader.GetModSystem<TerrainModules>();
        foreach (string name in modules.NotFollowed)
        {
            good = false;
            this.Log($"{name}: NOT followed; the log says why, further up");
        }

        if (modules.UnknownLandMaker is { } maker && !modules.NotFollowed.Contains(maker))
        {
            good = false;
            this.Log($"{maker}: builds the land in the game's place, and there is no module for it. The heights below are without it.");
        }

        if (modules.PatchersOfGenTerra is { Count: > 0 } patchers)
            this.Log($"the game's generator is patched by {string.Join(", ", patchers)}");

        foreach ((string name, WorldTerrain terrain) in modules.Followed)
        {
            this.Log($"{name}: {TerrainModules.Describe(terrain)}");
            foreach (ModuleCheck.Finding finding in ModuleCheck.Run(terrain, this.World()))
            {
                good &= finding.Result != ModuleCheck.Result.Failed;
                this.Log($"  {finding}");
            }
        }

        foreach ((string name, (int X, int Z)[] chunks) in this.squares)
        {
            WorldCheck.Heights heights = WorldCheck.CompareHeights(this.api, (x, z) => sampler.SampleColumnOrThrow(new WorldMapCoordinate(x, z), evenUnknownLand: true).Height, chunks, this.OpenedByCaves);
            WorldCheck.Rocks rocks = WorldCheck.CompareRocks(this.api, (x, z) => sampler.SampleColumnOrThrow(new WorldMapCoordinate(x, z), evenUnknownLand: true).TopRock, chunks);
            good &= heights.Good && rocks.Good;
            this.Log($"{name}: heights: {heights}");
            this.Log($"{name}: top rock: {rocks}");
        }

        int regionChunks = this.api.WorldManager.RegionSize / GlobalConstants.ChunkSize;
        foreach (WorldCheck.Map map in WorldCheck.CompareMaps(this.api, this.squares.SelectMany(square => square.Chunks).Select(chunk => (chunk.X / regionChunks, chunk.Z / regionChunks))))
        {
            good &= map.Good;
            this.Log(string.Create(CultureInfo.InvariantCulture, $"{map.Kind} map: {(map.Good ? "the same" : $"NOT the same: {map.Differ} of {map.Values} values differ, from {map.Where.From.X}, {map.Where.From.Z} to {map.Where.To.X}, {map.Where.To.Z}, the first {map.First.Ours} where the world has {map.First.World}")} in {map.Regions} regions"));
        }

        this.WriteColumns(sampler);
        if (Environment.GetEnvironmentVariable("SAMPLER_WORLDCHECK_DUMP") is { Length: > 0 } file)
            this.Dump(sampler, file);
        this.Log(good ? "RESULT: good" : "RESULT: not good");
    }

    private bool OpenedByCaves(int x, int z)
    {
        const int Size = GlobalConstants.ChunkSize;
        return this.api.WorldManager.GetMapChunk(x / Size, z / Size)?.GetModdata(CaveWatch.Key) is { } opened && opened[(z % Size * Size) + (x % Size)] != 0;
    }

    // Every column with both heights, to look into an error by. "river" is the blocks to the nearest river of Rivers or RiverGen,
    // as they and Watersheds note it: 0 is in one, and it is empty where none is near.
    private void WriteColumns(TerrainSamplerMod sampler)
    {
        string file = Path.Combine(GamePaths.DataPath, "columns.csv");
        using StreamWriter to = new(file);
        to.WriteLine("square,x,z,sampled,world,cave,river");
        foreach ((string name, (int X, int Z)[] chunks) in this.squares)
        {
            foreach ((int cx, int cz) in chunks)
            {
                if (this.api.WorldManager.GetMapChunk(cx, cz)?.WorldGenTerrainHeightMap is not { } heights)
                    continue;

                ushort[]? river = this.api.WorldManager.GetMapChunk(cx, cz).GetModdata<ushort[]>("riverDistance");
                for (int at = 0; at < heights.Length; at++)
                {
                    int x = (cx * GlobalConstants.ChunkSize) + (at % GlobalConstants.ChunkSize), z = (cz * GlobalConstants.ChunkSize) + (at / GlobalConstants.ChunkSize);
                    to.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name},{x},{z},{sampler.SampleColumnOrThrow(new WorldMapCoordinate(x, z), evenUnknownLand: true).Height},{heights[at]},{(this.OpenedByCaves(x, z) ? 1 : 0)},{(river?.Length == heights.Length ? river[at] : null)}"));
                }
            }
        }
    }

    private ModuleCheck.World World()
    {
        IWorldManagerAPI world = this.api.WorldManager;
        return new ModuleCheck.World { MapSizeX = world.MapSizeX, MapSizeY = world.MapSizeY, MapSizeZ = world.MapSizeZ, RegionSize = world.RegionSize };
    }

    private void Dump(TerrainSamplerMod sampler, string file)
    {
        IWorldManagerAPI world = this.api.WorldManager;
        using StreamWriter to = new(file);
        foreach ((int dx, int dz, int step) in ((int, int, int)[])[(0, 0, 1), (2000, -3000, 7), (0, 0, 97), (-61000, 40000, 97)])
        {
            for (int z = 0; z < 130; z++)
            {
                for (int x = 0; x < 130; x++)
                {
                    int wx = (world.MapSizeX / 2) + dx + (x * step), wz = (world.MapSizeZ / 2) + dz + (z * step);
                    to.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{wx} {wz} {sampler.SampleColumnWithTopRock(wx, wz)}"));
                }
            }
        }

        this.Log($"answers written to {file}");
    }
}

/// <summary>
/// Notes the columns whose ground a cave has taken away: a generator of ours straight before the game's caves and one
/// straight after. The sampler answers for the land without its caves, so those columns say nothing about it.
/// </summary>
public abstract class CaveWatch : ModSystem
{
    public const string Key = "samplerworldcheck:opened";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int X, int Z), ushort[]> before = new();

    protected const double Caves = 0.3;

    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

    protected static void Before(IChunkColumnGenerateRequest request)
        => before[(request.ChunkX, request.ChunkZ)] = (ushort[])request.Chunks[0].MapChunk.WorldGenTerrainHeightMap.Clone();

    protected static void After(IChunkColumnGenerateRequest request)
    {
        if (!before.TryRemove((request.ChunkX, request.ChunkZ), out ushort[]? heights))
            return;

        IMapChunk chunk = request.Chunks[0].MapChunk;
        chunk.SetModdata(Key, [.. heights.Select((height, at) => (byte)(chunk.WorldGenTerrainHeightMap[at] < height ? 1 : 0))]);
    }
}

public sealed class BeforeCaves : CaveWatch
{
    public override double ExecuteOrder() => Caves - 0.0001;

    public override void StartServerSide(ICoreServerAPI api) => api.Event.ChunkColumnGeneration(Before, EnumWorldGenPass.Terrain, "standard");
}

public sealed class AfterCaves : CaveWatch
{
    public override double ExecuteOrder() => Caves + 0.0001;

    public override void StartServerSide(ICoreServerAPI api) => api.Event.ChunkColumnGeneration(After, EnumWorldGenPass.Terrain, "standard");
}
