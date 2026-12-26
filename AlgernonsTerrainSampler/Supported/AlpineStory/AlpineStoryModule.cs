#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using AlgernonsTerrainSampler.Modules;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;
using ModSystem = Vintagestory.API.Common.ModSystem;

namespace AlgernonsTerrainSampler.Supported.AlpineStory;

internal sealed class AlpineStoryModule : TerrainModule
{
    public override string Name => "Alpine Story";

    public override WorldTerrain? Open(ModuleWorld world)
    {
        ModSystem? mod = world.Api.ModLoader.Systems.FirstOrDefault(system => system.GetType().Name == "AlpineStoryModSystem");
        if (mod == null)
            return null;

        AlpineTerrain terrain = new(world.Api, mod);
        _ = terrain.Height(world.MapSizeX / 2, world.MapSizeZ / 2);
        return terrain;
    }
}

/// <summary>
/// The mountains of the Alpine Story mod, which takes vanilla's <c>GenTerra</c> out and builds the land from pictures of the
/// Alps, turned and scaled around a grid of points. The sampler asks the mod's own classes for a column's height; they
/// read nothing that changes.
/// </summary>
internal sealed class AlpineTerrain : WorldTerrain, IBuildsLand, IPaintsMaps, INamesRock
{
    // Chunks between two mountains, as the mod's own generator has it.
    private const int ChunksApart = 15;
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private readonly ConstructorInfo newManager;
    private readonly MethodInfo elementsOf;
    private readonly MethodInfo highest;
    private readonly object?[] managerArguments;
    private readonly object?[] mapArguments;
    private readonly MethodInfo regionHeights;
    private readonly Func<int, int> rainAt;
    private readonly Func<int, int> temperatureAt;
    private readonly Func<int, int> forestAt;
    private readonly Func<int, int> shrubsAt;
    private readonly int chunksInRegion;
    private readonly ThreadLocal<(int X, int Z, object Manager, object Elements)?> chunk = new();

    public AlpineTerrain(ICoreServerAPI api, ModSystem mod)
    {
        object generator = Field(mod, "alpineMapGenerator");
        Type manager = Need(mod.GetType().Assembly.GetType("MapElementManager"), "MapElementManager");
        this.newManager = Need(manager.GetConstructors(Any).SingleOrDefault(c => c.GetParameters().Length == 7), "MapElementManager()");
        this.elementsOf = Need(manager.GetMethod("getLocalMapElements", Any), "getLocalMapElements");
        this.highest = Need(manager.GetMethod("getHighestValue", Any), "getHighestValue");
        if (this.highest.ReturnType != typeof((int, int)) || this.highest.GetParameters().Length != 7)
            throw new MissingMethodException("MapElementManager", "getHighestValue");

        this.managerArguments =
        [
            api, Field(generator, "uTool"), 0, 0, Field(generator, "min_height_custom"), Field(generator, "max_height_custom"), Field(generator, "height_maps"),
        ];

        // Its AlpineFloor writes the climate and the woods over the game's, by the height of the mountains there.
        object floor = Field(mod, "alpineFloor");
        this.mapArguments = [.. this.managerArguments];
        this.mapArguments[6] = Field(floor, "regionMaps");
        this.regionHeights = Need(manager.GetMethod("generateRegionMap", Any), "generateRegionMap");
        this.chunksInRegion = api.WorldManager.RegionSize / Mapping.CHUNK_SIZE;
        this.rainAt = Rule("getRainFromHeight");
        this.temperatureAt = Rule("getTemperatureFromHeight");
        this.forestAt = Rule("getForestFromHeight");
        this.shrubsAt = Rule("getShrubFromHeight");
        Func<int, int> Rule(string name) => Need(floor.GetType().GetMethod(name, Any), name).CreateDelegate<Func<int, int>>(floor);

        this.Fingerprint = mod.GetType().Assembly.GetName().Name + mod.Mod.Info.Version;
    }

    public override string Fingerprint { get; }

    /// <summary>It takes the game's own step over a dry sea floor out with the rest.</summary>
    public bool GameRaisesSeaFloor => false;

    /// <summary>The rock its land is made of. Its strata start five blocks down.</summary>
    public string? TopRock(int worldX, int worldZ, int height) => "game:rock-granite";

    /// <summary>The height of the ground at a column.</summary>
    public int Height(int worldX, int worldZ)
    {
        const int Size = Mapping.CHUNK_SIZE;
        int chunkX = worldX / Size, chunkZ = worldZ / Size;
        if (this.chunk.Value is not { } at || at.X != chunkX || at.Z != chunkZ)
        {
            object manager = this.newManager.Invoke(this.managerArguments);
            at = (chunkX, chunkZ, manager, Need(this.elementsOf.Invoke(manager, [ChunksApart, chunkX, chunkZ]), "getLocalMapElements"));
            this.chunk.Value = at;
        }

        int x = worldX % Size, z = worldZ % Size;
        int LevelAt(int lx, int lz)
            => (((int Level, int))this.highest.Invoke(at.Manager, [at.Elements, ChunksApart, chunkX, chunkZ, lx, lz, Size])!).Level;

        // The mod raises a block with a neighbour on a diagonal two or more above it, looking no further than the chunk.
        int level = LevelAt(x, z);
        bool raised = false;
        for (int corner = 0; corner < 4 && !raised; corner++)
        {
            int lx = x + ((corner & 1) == 0 ? -1 : 1), lz = z + ((corner & 2) == 0 ? -1 : 1);
            raised = lx is >= 0 and < Size && lz is >= 0 and < Size && LevelAt(lx, lz) > level + 1;
        }

        return level + (raised ? 1 : 0) - 1;
    }

    /// <summary>
    /// The climate and the shrubs it gives a map region over the game's, and the woods it leaves it. It thins the game's
    /// woods by a step with every chunk column it makes, down to a fifth of what the height can have, so that is where
    /// they start from here.
    /// </summary>
    public void Paint(RegionMapKind kind, IntDataMap2D map, int regionX, int regionZ)
    {
        switch (kind)
        {
            case RegionMapKind.Climate:
                this.Over(map, regionX, regionZ, 1f, (_, height) => (Math.Clamp(this.temperatureAt(height), 0, 255) << 16) + (this.rainAt(height) << 8));
                break;
            case RegionMapKind.Forest:
                this.Over(map, regionX, regionZ, 1f, (now, height) => (int)Math.Clamp(now, this.forestAt(height) * 0.2, this.forestAt(height)));
                break;
            case RegionMapKind.Shrubs:
                this.Over(map, regionX, regionZ, 0.5f, (_, height) => this.shrubsAt(height));
                break;
        }
    }

    private void Over(IntDataMap2D map, int regionX, int regionZ, float ratio, Func<int, int, int> write)
    {
        int chunkX = regionX * this.chunksInRegion, chunkZ = regionZ * this.chunksInRegion;
        object manager = this.newManager.Invoke(this.mapArguments);
        IntDataMap2D heights = (IntDataMap2D)Need(this.regionHeights.Invoke(manager, [ChunksApart, map, chunkX, chunkZ, this.chunksInRegion, ratio]), "generateRegionMap");
        for (int i = 0; i < map.Data.Length; i++)
            map.Data[i] = write(map.Data[i], heights.Data[i]);
    }

    public override void Dispose()
    {
        this.chunk.Dispose();
        base.Dispose();
    }

    private static object Field(object of, string name) => Need(of.GetType().GetField(name, Any)?.GetValue(of), name);

    private static T Need<T>(T? value, string name)
        where T : class
        => ModuleWorld.Need(value, name);
}
