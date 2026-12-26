#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using AlgernonsTerrainSampler.Modules;
using AlgernonsTerrainSampler.Terrain;
using ModSystem = Vintagestory.API.Common.ModSystem;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;
using Vintagestory.ServerMods.NoObf;
using static AlgernonsTerrainSampler.Mapping;

namespace AlgernonsTerrainSampler.Supported.Rivers;

internal sealed class RiversModule : TerrainModule
{
    public override string Name => "Rivers";

    public override WorldTerrain? Open(ModuleWorld world)
        => world.FindSystem("Rivers.RiversMod") is { } mod ? RiverTerrain.OfRivers(world.Api, mod.GetType().Assembly) : null;
}

internal sealed class RiverGenModule : TerrainModule
{
    public override string Name => "RiverGen";

    // Rivers took its place, and is the one that counts where both are there.
    public override double Order => 0.6;

    public override WorldTerrain? Open(ModuleWorld world)
        => world.FindSystem("RiverGen.RiverGenMod") is { } mod ? RiverTerrain.OfRiverGen(world.Api, mod.GetType().Assembly, world.Landforms) : null;
}

/// <summary>
/// The rivers and valleys of the Rivers and RiverGen mods, for the sampler to put in its heights as they do. Both replace
/// vanilla's <c>GenTerra</c> with one that is the same but for these: near a river the land is drawn towards a river
/// landform, upheaval fades, and the river's channel is cut out.
/// </summary>
/// <remarks>
/// <para>
/// Where the rivers run is asked of the mod's own classes, in regions of 32,768 blocks. One the world generator has made
/// is used as it is; it does not change. The sampler never has the mod make one, though, because making one reads the
/// game's ocean generator, which is not thread safe, and Rivers takes the list of places forced to be land out of it for
/// the duration: from another thread that could change the world. So a region is made with a stand-in for the game's API
/// whose <c>GenMaps</c> holds an ocean generator of the sampler's own.
/// </para>
/// <para>
/// Rivers also keeps each region's oceans on disk. Those are read from a copy, so that a region made before some setting
/// changed is the same here, and never written where the mod keeps them.
/// </para>
/// </remarks>
internal abstract class RiverTerrain : WorldTerrain, ICutsRivers
{
    private const int RegionsKept = 32;
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private readonly RegionCache<object> regions = new(RegionsKept);
    private readonly LandformVariant landform;
    private readonly dynamic valleyNoise;
    private readonly int seaLevel = TerraGenConfig.seaLevel;
    private readonly int aboveSeaLevel;
    private readonly int bankTop;
    private readonly float topFactor;
    private readonly RiversExtended? extended;

    private protected RiverTerrain(ICoreServerAPI api, object config, object valleyNoise, LandformVariant landform)
    {
        dynamic settings = config;
        this.valleyNoise = valleyNoise;
        this.landform = landform;
        this.extended = RiversExtended.TryCreate(api);
        this.ValleyWidth = (double)settings.maxValleyWidth;
        this.aboveSeaLevel = api.WorldManager.MapSizeY - this.seaLevel;
        this.bankTop = this.seaLevel + (int)settings.heightBoost;
        this.topFactor = this.extended?.TopFactor((float)settings.topFactor) ?? (float)settings.topFactor;
        this.Fingerprint = Identity(api, config) + this.extended?.Fingerprint;
    }

    // The mod, its version and its settings.
    private static string Identity(ICoreServerAPI api, object config)
        => $"{config.GetType().Assembly.GetName().Name} {ModuleWorld.VersionOf(api, config.GetType().Assembly)} {JsonSerializer.Serialize(config, config.GetType(), new JsonSerializerOptions { IncludeFields = true })}";

    /// <summary>
    /// The Rivers mod, its version and its settings, for the identity of land another mod has cut its rivers into; null when it
    /// is not there. A version whose settings cannot be read is known by its number alone.
    /// </summary>
    public static string? IdentityOfRivers(ICoreServerAPI api)
    {
        if (api.ModLoader.Systems.FirstOrDefault(system => system.GetType().FullName == "Rivers.RiversMod")?.GetType().Assembly is not { } mod)
            return null;

        try
        {
            return Identity(api, Config(mod, "Rivers.RiverConfig"));
        }
        catch (Exception)
        {
            return "Rivers " + ModuleWorld.VersionOf(api, mod);
        }
    }

    /// <summary>The mod and its settings, for the tile cache's identity.</summary>
    public override string Fingerprint { get; }

    /// <summary>
    /// The seed its <c>GenTerra</c> makes the land from. Both use the world's <c>Seed</c>, which since game 1.23 is not the
    /// one vanilla's land is made from (<see cref="WorldgenSeed"/>); a version that has followed the game is seen by its noise.
    /// </summary>
    public int Seed { get; private protected init; }

    private static int SeedOf(ICoreServerAPI api, string generator)
    {
        int world = api.WorldManager.Seed, worldgen = WorldgenSeed.Of(api.WorldManager);
        ModSystem? terra = api.ModLoader.GetModSystem(generator);
        return terra?.GetType().GetField("terrainNoise", Any)?.GetValue(terra) is NewNormalizedSimplexFractalNoise noise
            && noise.octaveSeeds.SequenceEqual(NewNormalizedSimplexFractalNoise.FromDefaultOctaves(noise.octaveSeeds.Length, 1.0, 0.9, worldgen).octaveSeeds)
            ? worldgen
            : world;
    }

    private protected double ValleyWidth { get; }

    /// <summary>The rivers of the Rivers mod, or null when another mod has taken the terrain over from it.</summary>
    public static RiverTerrain? OfRivers(ICoreServerAPI api, Assembly mod) => Rivers.Create(api, mod);

    /// <summary>The rivers of the RiverGen mod.</summary>
    public static RiverTerrain OfRiverGen(ICoreServerAPI api, Assembly mod, LandformsWorldProperty landforms) => RiverGen.Create(api, mod, landforms);

    /// <summary>The rivers that reach one chunk.</summary>
    private sealed class Chunk : IRiversOfChunk
    {
        private readonly RiverTerrain rivers;
        private readonly Func<int, int, (double Distance, double Bank)>? nearest;

        public Chunk(RiverTerrain rivers, Func<int, int, (double Distance, double Bank)>? nearest)
        {
            this.rivers = rivers;
            this.nearest = nearest;
        }

        public RiverColumn At(int x, int z)
        {
            if (this.nearest == null)
                return default;

            (double distance, double bank) = this.nearest(x, z);
            ushort whole = (ushort)distance;
            if (distance >= this.rivers.ValleyWidth && distance > 10)
                return new RiverColumn { Distance = whole };

            float land = 1f;
            if (distance < this.rivers.ValleyWidth)
            {
                double open = Math.Max(0.02, this.rivers.Openness(Math.Clamp((double)(float)this.rivers.valleyNoise.GetNoise(x, z) * this.rivers.NoiseExpansion, -1.0, 1.0)));
                if (open < 1.0)
                {
                    land = (float)(open + ((1.0 - open) * this.rivers.Falloff(distance / this.rivers.ValleyWidth)));
                    land *= land;
                }
            }

            int depth = (int)(bank * this.rivers.aboveSeaLevel);
            return new RiverColumn(
                this.rivers.landform,
                1f - land,
                distance <= 0,
                this.rivers.bankTop - depth,
                this.rivers.bankTop + (depth * this.rivers.topFactor),
                whole >= 10 ? 1f : whole / 10f)
            {
                Distance = whole,
            };
        }
    }

    /// <summary>The rivers near a chunk. Safe from any thread.</summary>
    public IRiversOfChunk ForChunk(int chunkX, int chunkZ)
    {
        int size = this.ChunksInRegion;
        (int x, int z) = (chunkX / size, chunkZ / size);
        return new Chunk(this, this.Nearest(this.regions.GetOrAdd(x, z, () => this.GameRegion(x, z) ?? this.MakeRegion(x, z)), chunkX, chunkZ));
    }

    private protected abstract int ChunksInRegion { get; }

    private protected abstract double NoiseExpansion { get; }

    /// <summary>The height a column has once what is done to the land near rivers after it is made is done.</summary>
    public int Shore(in RiverColumn river, int worldX, int worldZ, int height)
        => this.extended != null && river.Distance is { } distance ? this.extended.Shore(distance, worldX, worldZ, height) : height;

    // How far up a valley's side a column is, from how far from the river it is; both 0 to 1.
    private double Falloff(double distance) => this.extended?.Falloff(distance) ?? distance;

    /// <summary>How much of the land is left at a river, from the valley noise in -1 to 1.</summary>
    private protected abstract double Openness(double noise);

    private protected abstract object MakeRegion(int regionX, int regionZ);

    /// <summary>The region if the world generator has made it already: making one can take half a minute.</summary>
    private protected abstract object? GameRegion(int regionX, int regionZ);

    /// <summary>The distance to the nearest river and how deep it is there, by world position; null when none is near.</summary>
    private protected abstract Func<int, int, (double Distance, double Bank)>? Nearest(object region, int chunkX, int chunkZ);

    private static Type Need(Assembly assembly, string name) => assembly.GetType(name) ?? throw new TypeLoadException(name);

    private static object Config(Assembly assembly, string name)
        => Need(assembly, name).GetProperty("Loaded", Any)?.GetValue(null) ?? throw new MissingMemberException(name, "Loaded");

    /// <summary>Rivers 5.</summary>
    private sealed class Rivers : RiverTerrain
    {
        private readonly ICoreServerAPI api;
        private readonly Type region;
        // Further than any river reaches over a region's edge.
        private const int EdgeChunks = 32;

        private readonly dynamic generator;
        private readonly IDictionary? gameRegions;
        private readonly double strengthMin;
        private readonly double strengthMax;

        private Rivers(ICoreServerAPI api, Assembly mod, object config, object valleyNoise, LandformVariant landform)
            : base(api, config, valleyNoise, landform)
        {
            dynamic settings = config;
            this.api = api;
            this.region = Need(mod, "Rivers.RiverRegion");
            this.gameRegions = mod.GetType("Rivers.RiverRegionCache")?.GetField("regions", Any)?.GetValue(null) as IDictionary;
            this.generator = Activator.CreateInstance(Need(mod, "Rivers.RiverGenerator"), api)!;
            this.ChunksInRegion = (int)settings.ChunksInRegion;
            this.Seed = SeedOf(api, "Rivers.NewGenTerra");
            this.NoiseExpansion = (float)settings.noiseExpansion;
            this.strengthMin = 1f - (float)settings.valleyStrengthMin;
            this.strengthMax = 1f - (float)settings.valleyStrengthMax;
        }

        private protected override int ChunksInRegion { get; }

        private protected override double NoiseExpansion { get; }

        public static Rivers? Create(ICoreServerAPI api, Assembly mod)
        {
            Type rivers = Need(mod, "Rivers.RiversApi");
            if (rivers.GetProperty("TurnOffGeneration", Any)?.GetValue(null) is true)
                return null;

            object valleyNoise = rivers.GetField("valleyNoise", Any)?.GetValue(null) ?? throw new MissingFieldException("RiversApi", "valleyNoise");
            object instance = rivers.GetProperty("Instance", Any)?.GetValue(null) ?? throw new MissingMemberException("RiversApi", "Instance");
            LandformVariant landform = (LandformVariant)((dynamic)instance).CreateRiverVariant();
            return new Rivers(api, mod, Config(mod, "Rivers.RiverConfig"), valleyNoise, landform);
        }

        private protected override object? GameRegion(int regionX, int regionZ)
        {
            // Rivers Extended has a region make its neighbours with the API the region was made with, in that API's cache.
            if (this.extended != null)
                return null;

            dynamic? region = this.gameRegions?[(regionX, regionZ)];
            return region?.IsValueCreated == true ? region!.Value : null;
        }

        private protected override double Openness(double noise)
            => this.strengthMin + ((this.strengthMax - this.strengthMin) * ((noise + 1.0) / 2.0));

        private protected override object MakeRegion(int regionX, int regionZ)
        {
            string file = $"{regionX}_{regionZ}.bin";
            string saved = Path.Combine(GamePaths.DataPath, "RiverCache", this.api.World.SavegameIdentifier, file);
            DirectoryInfo own = Directory.CreateTempSubdirectory("terrainsampler-rivers-");
            try
            {
                if (File.Exists(saved))
                    File.Copy(saved, Path.Combine(own.FullName, file));

                // Path.Combine with a rooted path is that path, so the region keeps its file in the folder given here.
                return Activator.CreateInstance(this.region, StandInApi.Create(this.api, own.FullName), regionX, regionZ)!;
            }
            finally
            {
                own.Delete(recursive: true);
            }
        }

        // A region past the map's first row or column, where there is no land: the mod's own class throws when made there.
        private object NoRivers(int regionX, int regionZ)
        {
            object empty = RuntimeHelpers.GetUninitializedObject(this.region);
            Set("config", type => Config(type.Assembly, "Rivers.RiverConfig"));
            Set("regionIndex", type => Activator.CreateInstance(type, regionX, regionZ)!);
            Set("segmentsForSampling", type => Activator.CreateInstance(type)!);
            return empty;

            void Set(string name, Func<Type, object> value)
            {
                FieldInfo field = this.region.GetField(name, Any) ?? throw new MissingFieldException(this.region.Name, name);
                field.SetValue(empty, value(field.FieldType));
            }
        }

        private protected override Func<int, int, (double Distance, double Bank)>? Nearest(object region, int chunkX, int chunkZ)
        {
            dynamic rivers = region;
            dynamic segments = this.extended == null ? rivers.GetSegmentsNearChunk(chunkX, chunkZ) : this.SegmentsWithNeighbours(rivers, chunkX, chunkZ);
            if (segments.Length == 0)
                return null;

            dynamic start = rivers.GlobalRegionStart;
            double startX = start.X, startZ = start.Y;
            return (x, z) =>
            {
                dynamic sample = this.generator.SampleRiver(segments, x - startX, z - startZ);
                return ((double)sample.riverDistance, (double)sample.bankFactor);
            };
        }

        // Rivers Extended looks for rivers over the edge of a region as well, and makes the region there if its API's cache
        // has none. The sampler's own are put there first: they read the oceans the mod keeps on disk, and are kept.
        private dynamic SegmentsWithNeighbours(dynamic region, int chunkX, int chunkZ)
        {
            (int regionX, int regionZ) = (chunkX / this.ChunksInRegion, chunkZ / this.ChunksInRegion);
            (int x, int z) = (chunkX % this.ChunksInRegion, chunkZ % this.ChunksInRegion);
            List<(string Key, object Region)> near = [];
            for (int dx = x < EdgeChunks ? -1 : 0; dx <= (x >= this.ChunksInRegion - EdgeChunks ? 1 : 0); dx++)
            {
                for (int dz = z < EdgeChunks ? -1 : 0; dz <= (z >= this.ChunksInRegion - EdgeChunks ? 1 : 0); dz++)
                {
                    (int otherX, int otherZ) = (regionX + dx, regionZ + dz);
                    if (dx != 0 || dz != 0)
                        near.Add(($"{otherX}-{otherZ}", this.regions.GetOrAdd(otherX, otherZ, () => otherX < 0 || otherZ < 0 ? this.NoRivers(otherX, otherZ) : this.MakeRegion(otherX, otherZ))));
                }
            }

            ICoreServerAPI own = region.sapi;
            lock (own)
            {
                foreach ((string key, object other) in near)
                    own.ObjectCache[key] = other;
                return region.GetSegmentsNearChunk(chunkX, chunkZ);
            }
        }
    }

    /// <summary>RiverGen 1, by which Rivers was replaced.</summary>
    private sealed class RiverGen : RiverTerrain
    {
        private const int ChunkSize = 32;

        private readonly ICoreServerAPI api;
        private readonly Type plate;
        private readonly Type segment;
        private readonly dynamic generator;
        private readonly Func<dynamic, dynamic, dynamic, double> distanceToLine;

        private RiverGen(ICoreServerAPI api, Assembly mod, object config, object valleyNoise, LandformVariant landform)
            : base(api, config, valleyNoise, landform)
        {
            dynamic settings = config;
            this.api = api;
            this.plate = Need(mod, "RiverGen.TectonicPlate");
            this.segment = Need(mod, "RiverGen.RiverSegment");
            this.generator = Activator.CreateInstance(Need(mod, "RiverGen.RiverGenerator"), api)!;
            this.Seed = SeedOf(api, "RiverGen.NewGenTerra");
            this.ChunksInRegion = (int)settings.zoneSize * (int)settings.zonesInPlate / ChunkSize;
            this.distanceToLine = Need(mod, "RiverGen.RiverMath").GetMethod("DistanceToLine", Any)!
                .CreateDelegate<Func<Vintagestory.API.MathTools.Vec2d, Vintagestory.API.MathTools.Vec2d, Vintagestory.API.MathTools.Vec2d, double>>() is { } distance
                ? (point, from, to) => distance(point, from, to)
                : throw new MissingMethodException("RiverMath", "DistanceToLine");
        }

        private protected override int ChunksInRegion { get; }

        private protected override double NoiseExpansion => 2.0;

        public static RiverGen Create(ICoreServerAPI api, Assembly mod, LandformsWorldProperty landforms)
        {
            ModSystem terra = api.ModLoader.GetModSystem("RiverGen.NewGenTerra") ?? throw new TypeLoadException("RiverGen.NewGenTerra");
            object valleyNoise = terra.GetType().GetField("valleyNoise", Any)?.GetValue(terra) ?? throw new MissingFieldException("NewGenTerra", "valleyNoise");
            LandformVariant landform = landforms.LandFormsByIndex.First(variant => variant.Code.Path == "riverlandform");

            // Its GenTerra moves this landform's key positions and then asks LandformVariant to work them out again, but looks
            // for a public method and vanilla's is private, so nothing happens: the landform stays as its asset has it.
            return new RiverGen(api, mod, Config(mod, "RiverGen.RiverConfig"), valleyNoise, landform);
        }

        private protected override double Openness(double noise) => (noise + 1.0) / 2.0;

        // The game's object cache is a plain dictionary its worldgen thread adds to; a look that fails only costs the time to
        // make the region again.
        private protected override object? GameRegion(int regionX, int regionZ)
        {
            try
            {
                return this.api.ObjectCache.TryGetValue($"{regionX}+{regionZ}", out object? region) && region?.GetType() == this.plate ? region : null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        private protected override object MakeRegion(int regionX, int regionZ)
            => Activator.CreateInstance(this.plate, StandInApi.Create(this.api, this.api.World.SavegameIdentifier), regionX, regionZ)!;

        private protected override Func<int, int, (double Distance, double Bank)>? Nearest(object region, int chunkX, int chunkZ)
        {
            // The rivers its GenTerra takes for a chunk: first by the chunk's middle, then by its corners. Which are taken
            // decides where a river ends, so this follows it.
            dynamic rivers = region;
            double left = chunkX % this.ChunksInRegion * ChunkSize, top = chunkZ % this.ChunksInRegion * ChunkSize;
            Vintagestory.API.MathTools.Vec2d middle = new(left + (ChunkSize / 2), top + (ChunkSize / 2));
            List<object> near = [];
            foreach (dynamic river in rivers.rivers)
            {
                if (middle.DistanceTo((Vintagestory.API.MathTools.Vec2d)river.startPos) > (double)river.radius)
                    continue;

                foreach (dynamic node in river.nodes)
                {
                    if (!(this.distanceToLine(middle, node.startPos, node.endPos) < this.ValleyWidth + 512.0))
                        continue;

                    foreach (dynamic part in node.segments)
                    {
                        if (this.distanceToLine(middle, part.startPos, part.endPos) < this.ValleyWidth + (double)part.riverNode.startSize + 128.0)
                            near.Add((object)part);
                    }
                }
            }

            if (near.Count == 0)
                return null;

            Array all = Array.CreateInstance(this.segment, near.Count);
            for (int i = 0; i < near.Count; i++)
                all.SetValue(near[i], i);

            dynamic valid = Activator.CreateInstance(typeof(List<>).MakeGenericType(this.segment))!;
            const double far = ChunkSize - 1;
            foreach ((double x, double z) in new[] { (0.0, 0.0), (far, 0.0), (0.0, far), (far, far) })
                this.generator.ValidateSegments((dynamic)all, this.ValleyWidth, left + x, top + z, valid);

            dynamic taken = valid.ToArray();
            if (taken.Length == 0)
                return null;

            return (x, z) =>
            {
                dynamic sample = this.generator.SampleRiver(taken, left + (x % ChunkSize), top + (z % ChunkSize));
                return ((double)sample.riverDistance, (double)sample.bankFactor);
            };
        }
    }

    /// <summary>
    /// The game's API as a river region sees it: the same but for <c>GenMaps</c>, which has an ocean generator of the
    /// sampler's own, for map regions, which have the sampler's climate and nothing else, for the object cache, which the
    /// game's thread writes to, and for the save's identifier, which names the folder Rivers keeps its regions in.
    /// </summary>
    public class StandInApi : DispatchProxy
    {
        private object target = null!;
        private GenMaps maps = null!;
        private string saveFolder = null!;
        private Dictionary<string, object> objects = null!;
        private GenMapsSubstitutions.SamplerGenMaps sampler = null!;
        private int regionSize;

        internal static ICoreServerAPI Create(ICoreServerAPI api, string saveFolder)
        {
            GenMaps game = api.ModLoader.GetModSystem<GenMaps>();
            GenMaps maps = new()
            {
                noiseSizeOcean = api.WorldManager.RegionSize / TerraGenConfig.oceanMapScale,
                oceanGen = GenMapsSubstitutions.SamplerGenMaps.MakeOceanLayer(api, game, api.ModLoader.GetModSystem<TerrainModules>().Running),
            };
            return (ICoreServerAPI)new StandInApi
            {
                maps = maps,
                saveFolder = saveFolder,
                objects = [],
                sampler = api.ModLoader.GetModSystem<GenMapsSubstitutions.SamplerGenMaps>(),
                regionSize = api.WorldManager.RegionSize,
            }.Wrap(typeof(ICoreServerAPI), api);
        }

        // Rivers Extended asks for the climate where a river would start. Without a region it would make the map itself, with
        // the game's generator and in a dictionary it shares with the world generator's thread.
        private static Vintagestory.API.Common.IMapRegion Region(GenMapsSubstitutions.SamplerGenMaps sampler, int x, int z, int size)
        {
            Vintagestory.API.Datastructures.IntDataMap2D climate = sampler.UnforcedClimateMap(new RegionMapCoordinate(x, z), size);
            return StandIn.Of<Vintagestory.API.Common.IMapRegion>((method, _) => method switch
            {
                "get_ClimateMap" => climate,

                // Its river mouths look for the sea here. When the game makes a river region few of the map regions under it
                // exist, and without one the mod lengthens the mouth by a fixed amount: so there is none here either.
                "get_OceanMap" => null,
                _ => throw new NotSupportedException(method),
            });
        }

        // The same stand-in over another part of the API.
        private object Wrap(Type type, object target)
        {
            StandInApi proxy = (StandInApi)DispatchProxy.Create(type, typeof(StandInApi));
            proxy.target = target;
            proxy.maps = this.maps;
            proxy.saveFolder = this.saveFolder;
            proxy.objects = this.objects;
            proxy.sampler = this.sampler;
            proxy.regionSize = this.regionSize;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "get_SavegameIdentifier")
                return this.saveFolder;
            if (method.Name == "get_ObjectCache")
                return this.objects;
            if (method.Name == "GetMapRegion" && args is [int regionX, int regionZ])
                return Region(this.sampler, regionX, regionZ, this.regionSize);

            if (method.Name == "GetModSystem" && method.IsGenericMethod && method.GetGenericArguments()[0] == typeof(GenMaps))
                return this.maps;

            try
            {
                object? result = method.Invoke(this.target, args);
                return result != null && method.Name is "get_ModLoader" or "get_World" or "get_WorldManager" ? this.Wrap(method.ReturnType, result!) : result;
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }
}
