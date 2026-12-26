#nullable enable
using System;
using System.Linq;
using System.Reflection;
using AlgernonsTerrainSampler.GenMapsSubstitutions;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;
using Vintagestory.ServerMods.NoObf;

namespace AlgernonsTerrainSampler.Modules;

/// <summary>What a module is given of the world it is opened for.</summary>
public sealed class ModuleWorld
{
    private readonly string module;
    private TerrainSamplerGenTerra? genTerra;

    internal ModuleWorld(ICoreServerAPI api, string module)
    {
        this.Api = api;
        this.module = module;
    }

    /// <summary>The game's API. Its world generation is not to be used from here: see <see cref="Map"/>.</summary>
    public ICoreServerAPI Api { get; }

    /// <summary>
    /// The seed the game makes its terrain from. Not <c>WorldManager.Seed</c>: from game 1.23 that is another number, which
    /// clients are told, and this one is a secret of the server's. Never put it in a fingerprint. Whichever of the two the mod's
    /// generator uses, its module must use too.
    /// </summary>
    public int Seed => WorldgenSeed.Of(this.Api.WorldManager);

    public int SeaLevel => TerraGenConfig.seaLevel;

    public int MapSizeX => this.Api.WorldManager.MapSizeX;

    public int MapSizeY => this.Api.WorldManager.MapSizeY;

    public int MapSizeZ => this.Api.WorldManager.MapSizeZ;

    /// <summary>A map region's side in blocks.</summary>
    public int RegionSize => this.Api.WorldManager.RegionSize;

    /// <summary>The world's landforms, as the sampler has loaded them, with what mods patch into the asset.</summary>
    public LandformsWorldProperty Landforms => this.GenTerra.Landforms;

    /// <summary>The mod with this id, or null when it is not there or not enabled.</summary>
    public Mod? FindMod(string modId) => this.Api.ModLoader.IsModEnabled(modId) ? this.Api.ModLoader.GetMod(modId) : null;

    /// <summary>The mod system of this full type name (<c>"TerraPrety.TerraPretyModSystem"</c>), or null.</summary>
    public ModSystem? FindSystem(string fullTypeName) => this.Api.ModLoader.Systems.FirstOrDefault(system => system.GetType().FullName == fullTypeName);

    /// <summary>
    /// The sampler's own map of a region, everything painted over it included: the same values the game's region has or will
    /// have. Do not change it. There whenever a column is asked for, from any thread.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The world's generators are not all through yet (<see cref="WorldTerrain.Settled"/> is still too early), or it is asked
    /// for from within <see cref="IPaintsMaps.Paint"/>: a map that waits for another may wait for itself.
    /// </exception>
    public IntDataMap2D Map(RegionMapKind kind, int regionX, int regionZ)
        => RunningModules.IsPainting
            ? throw new InvalidOperationException("A region's maps cannot be asked for while one of them is painted.")
            : this.GenTerra.MapOfRegion(kind, new RegionMapCoordinate(regionX, regionZ));

    /// <summary>
    /// The height a column ends with once the game has raised a dry sea floor (<c>GenBlockLayers</c>), for a module that
    /// answers for whole columns. The height itself where that does not apply, or a mod has taken it out.
    /// </summary>
    public int RaiseSeaFloor(int worldX, int worldZ, int height)
        => this.GenTerra is { Maps.IsReady: true, SeaFloorIsRaised: true } ready
            ? ready.RaiseSeaFloor(new WorldMapCoordinate(worldX, worldZ), height)
            : height;

    /// <summary>Says something in the server's log, under the module's name.</summary>
    public void Note(string message) => this.Api.Logger.Notification("AlgernonsTerrainSampler: {0}: {1}", this.module, message);

    /// <inheritdoc cref="Note"/>
    public void Warn(string message) => this.Api.Logger.Warning("AlgernonsTerrainSampler: {0}: {1}", this.module, message);

    /// <summary>
    /// The version of the mod an assembly belongs to, for a fingerprint. Not the assembly's own version: many mods never
    /// change theirs.
    /// </summary>
    public static string VersionOf(ICoreServerAPI api, Assembly mod)
        => api.ModLoader.Systems.FirstOrDefault(system => system.GetType().Assembly == mod)?.Mod?.Info?.Version ?? mod.GetName().Version?.ToString() ?? "";

    /// <summary>
    /// The thing looked for in the mod, or an exception that names it: for reflection, where null means a version of the mod
    /// that the module was not made for.
    /// </summary>
    public static T Need<T>(T? found, string what)
        where T : class
        => found ?? throw new MissingMemberException($"it has no {what}");

    private TerrainSamplerGenTerra GenTerra
        => this.genTerra ??= this.Api.ModLoader.GetModSystem<TerrainSamplerGenTerra>() ?? throw new InvalidOperationException("The sampler has not started.");
}
