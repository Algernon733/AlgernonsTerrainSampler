#nullable enable
using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.Server;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.GenMapsSubstitutions;

/// <summary>
/// The places whose landform, upheaval and climate the game forces after a region's maps are generated: vanilla's story
/// structures and any mod's. Without them the sampler's heights are wrong for hundreds of blocks round each.
/// </summary>
/// <remarks>
/// The game's own methods are called, on a stand-in region that holds only the sampler's map, so what a mod changes in them
/// is done here too. They read the list of places and stateless noise, and change nothing but the map they are given.
/// </remarks>
internal sealed class ForcedPlaces
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private readonly GenMaps gameMaps;
    private readonly FieldInfo landforms;
    private readonly FieldInfo climates;
    private readonly MethodInfo forceLandform;
    private readonly MethodInfo forceNoUpheaval;
    private readonly MethodInfo forceClimate;

    private ForcedPlaces(GenMaps gameMaps, FieldInfo landforms, FieldInfo climates, MethodInfo forceLandform, MethodInfo forceNoUpheaval, MethodInfo forceClimate)
    {
        this.gameMaps = gameMaps;
        this.landforms = landforms;
        this.climates = climates;
        this.forceLandform = forceLandform;
        this.forceNoUpheaval = forceNoUpheaval;
        this.forceClimate = forceClimate;
    }

    /// <summary>For this world, or null, with a warning, when this game version does it another way.</summary>
    public static ForcedPlaces? TryCreate(GenMaps gameMaps, ILogger logger)
    {
        FieldInfo? landforms = typeof(GenMaps).GetField("forceLandforms", Any);
        FieldInfo? climates = typeof(GenMaps).GetField("forceClimate", Any);
        MethodInfo? landform = Method("forceLandform", typeof(ForceLandform));
        MethodInfo? upheaval = Method("forceNoUpheavel", typeof(ForceLandform));
        MethodInfo? climate = Method("ForceClimate", typeof(ForceClimate));
        if (landforms != null && climates != null && landform != null && upheaval != null && climate != null)
            return new ForcedPlaces(gameMaps, landforms, climates, landform, upheaval, climate);

        logger.Warning("AlgernonsTerrainSampler: this game version forces the land at story structures in a way the sampler does not know, so heights near them will not match the world's.");
        return null;
    }

    private static MethodInfo? Method(string name, Type place)
        => typeof(GenMaps).GetMethod(name, Any, [typeof(IMapRegion), typeof(int), typeof(int), typeof(int), typeof(int), place]);

    public void Landform(IntDataMap2D map, int regionX, int regionZ, int regionSize)
        => this.Apply(this.landforms, this.forceLandform, new ServerMapRegion { LandformMap = map }, regionX, regionZ, TerraGenConfig.landformMapPadding, regionSize);

    public void Upheaval(IntDataMap2D map, int regionX, int regionZ, int regionSize)
        => this.Apply(this.landforms, this.forceNoUpheaval, new ServerMapRegion { UpheavelMap = map }, regionX, regionZ, 3, regionSize);

    // The landform map's padding, not the climate map's: that is what GenMaps.OnMapRegionGen passes.
    public void Climate(IntDataMap2D map, int regionX, int regionZ, int regionSize)
        => this.Apply(this.climates, this.forceClimate, new ServerMapRegion { ClimateMap = map }, regionX, regionZ, TerraGenConfig.landformMapPadding, regionSize);

    private void Apply(FieldInfo places, MethodInfo force, ServerMapRegion region, int regionX, int regionZ, int padding, int regionSize)
    {
        foreach (object place in ((IEnumerable)places.GetValue(this.gameMaps)!).Cast<object>().ToArray())
            force.Invoke(this.gameMaps, [region, regionX, regionZ, padding, regionSize, place]);
    }

    /// <summary>Every place, for the tile cache's identity.</summary>
    public string Fingerprint()
    {
        static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
        static string At(BlockPos pos, int radius) => $"{Number(pos.X)},{Number(pos.Z)},{Number(radius)}";
        return string.Join(";", ((IEnumerable)this.landforms.GetValue(this.gameMaps)!).Cast<ForceLandform>().Select(place => $"{place.LandformCode}@{At(place.CenterPos, place.Radius)}")
            .Concat(((IEnumerable)this.climates.GetValue(this.gameMaps)!).Cast<ForceClimate>().Select(place => $"{Number(place.Climate)}@{At(place.CenterPos, place.Radius)}")));
    }
}
