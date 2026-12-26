#nullable enable
using System;
using System.Linq;
using System.Reflection;
using AlgernonsTerrainSampler.Modules;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Supported.RealisticWorlds;

internal sealed class RealisticWorldsModule : TerrainModule
{
    public override string Name => "I Want Realistic Worlds";

    public override WorldTerrain? Open(ModuleWorld world)
        => world.FindSystem("IWantRealisticWorlds.Core.MapGenerators")?.GetType() is { } maps
            ? new RealisticWorldsTerrain(
                world,
                maps.Assembly,
                ModuleWorld.Need(maps.GetProperty("Pipeline", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)?.GetValue(null), "Pipeline"))
            : null;
}

/// <summary>
/// The land of I Want Realistic Worlds. It works out plates, coasts and winds for the whole world before anything is
/// generated, paints them over each map region's maps, and builds its columns over vanilla's from two of those. Here its own
/// painters are run on the sampler's maps and its own functions on them; what it works out does not change afterwards.
/// </summary>
internal sealed class RealisticWorldsTerrain : WorldTerrain, IBuildsLand, IPaintsMaps
{
    private const int Size = Mapping.CHUNK_SIZE;
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private delegate double SurfaceAt(ReadOnlySpan<double> stencil, double x, double z);

    private delegate bool StencilOf(IntDataMap2D map, int chunkX, int chunkZ, Span<double> stencil);

    private delegate void Painter(int[] data, int size, int padding, int regionX, int regionZ);

    private readonly Painter ocean;
    private readonly Painter upheaval;
    private readonly Painter climate;
    private readonly Painter provinces;
    private readonly StencilOf stencil;
    private readonly SurfaceAt surface;
    private readonly Func<double, int, int, int> altitude;
    private readonly Func<double, double> round;
    private readonly double depthPerValue;
    private readonly int worldHeight;
    private readonly ModuleWorld world;
    private readonly int regionSize;

    public RealisticWorldsTerrain(ModuleWorld world, Assembly mod, object plan)
    {
        ICoreServerAPI api = world.Api;
        this.world = world;
        this.regionSize = world.RegionSize;
        Type maps = Need(mod.GetType("IWantRealisticWorlds.Core.MapGenerators"), "MapGenerators");
        this.ocean = Paints("PaintOcean");
        this.upheaval = Paints("PaintUpheaval");
        this.climate = Paints("PaintClimate");
        this.provinces = Paints("PaintProvince");

        Type columns = Need(mod.GetType("IWantRealisticWorlds.Core.ColumnBuilder"), "ColumnBuilder");
        object builder = Need(api.ModLoader.Systems.FirstOrDefault(system => system.GetType() == columns), "ColumnBuilder");
        this.stencil = Need(columns.GetMethod("Stencil16", Any), "Stencil16").CreateDelegate<StencilOf>(builder);
        this.surface = Need(columns.GetMethod("SampleSurface", Any), "SampleSurface").CreateDelegate<SurfaceAt>();
        this.altitude = Need(columns.GetMethod("AltitudeForByte", Any), "AltitudeForByte").CreateDelegate<Func<double, int, int, int>>();
        this.round = Need(mod.GetType("IWantRealisticWorlds.Worldgen.WorldgenMath")?.GetMethod("Round", Any, [typeof(double)]), "WorldgenMath.Round").CreateDelegate<Func<double, double>>();
        this.depthPerValue = (double)Need(columns.GetField("oceanicityFac", Any)?.GetValue(builder), "oceanicityFac");
        this.worldHeight = api.WorldManager.MapSizeY;
        this.Fingerprint = mod.GetName().Name + ModuleWorld.VersionOf(api, mod);

        Painter Paints(string name) => Need(maps.GetMethod(name, Any), name).CreateDelegate<Painter>(plan);
    }

    public override string Fingerprint { get; }

    public void Paint(RegionMapKind kind, IntDataMap2D map, int regionX, int regionZ)
    {
        Painter? painter = kind switch
        {
            RegionMapKind.Ocean => this.ocean,
            RegionMapKind.Upheaval => this.upheaval,
            RegionMapKind.Climate => this.climate,
            RegionMapKind.Provinces => this.provinces,
            _ => null,
        };
        painter?.Invoke(map.Data, map.Size, map.TopLeftPadding, regionX, regionZ);
    }

    /// <summary>The height a column is built to, from its region's painted maps.</summary>
    public int Height(int worldX, int worldZ)
    {
        IntDataMap2D upheaval = this.world.Map(RegionMapKind.Upheaval, worldX / this.regionSize, worldZ / this.regionSize);
        IntDataMap2D ocean = this.world.Map(RegionMapKind.Ocean, worldX / this.regionSize, worldZ / this.regionSize);
        int chunkX = worldX / Size, chunkZ = worldZ / Size;
        double x = worldX % Size / (double)Size, z = worldZ % Size / (double)Size;
        Span<double> values = stackalloc double[16];
        if (this.stencil(ocean, chunkX, chunkZ, values))
        {
            int depth = (int)this.round((int)this.round(this.surface(values, x, z)) * this.depthPerValue);
            if (depth > 0)
                return Math.Max(1, TerraGenConfig.seaLevel - depth);
        }

        return this.stencil(upheaval, chunkX, chunkZ, values)
            ? this.altitude(this.surface(values, x, z), TerraGenConfig.seaLevel, this.worldHeight)
            : throw new InvalidOperationException($"No upheaval map for chunk {chunkX}, {chunkZ}.");
    }

    private static T Need<T>(T? value, string name)
        where T : class
        => ModuleWorld.Need(value, name);
}
