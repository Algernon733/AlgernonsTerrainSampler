#nullable enable
using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Reflection;
using AlgernonsTerrainSampler.Modules;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Supported.Watersheds;

/// <summary>
/// The places the game and mods force to a landform or a climate, story structures above all, as Watersheds keeps them. It
/// takes <c>GenMaps.ForceLandformAt</c> and <c>ForceClimateAt</c> over into lists of its own, so the game's lists, which the
/// sampler goes by otherwise, stay empty. Its heights have these places in them; the maps have not until they are painted here.
/// </summary>
/// <remarks>
/// Its own methods are called, on the sampler's map. They read the list of places and stateless noise, and change nothing but
/// the map they are given: Watersheds itself calls them from several threads. Read in 7.0.6.
/// </remarks>
internal sealed class WatershedsForcedPlaces
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private readonly ModSystem maps;
    private readonly FieldInfo landforms;
    private readonly FieldInfo climates;
    private readonly MethodInfo forceLandform;
    private readonly MethodInfo forceNoUpheaval;
    private readonly MethodInfo forceClimate;

    private WatershedsForcedPlaces(ModSystem maps, FieldInfo landforms, FieldInfo climates, MethodInfo forceLandform, MethodInfo forceNoUpheaval, MethodInfo forceClimate)
    {
        this.maps = maps;
        this.landforms = landforms;
        this.climates = climates;
        this.forceLandform = forceLandform;
        this.forceNoUpheaval = forceNoUpheaval;
        this.forceClimate = forceClimate;
    }

    /// <summary>For this version of it, or null when it does it another way.</summary>
    public static WatershedsForcedPlaces? TryCreate(ModSystem? maps)
    {
        FieldInfo? landforms = maps?.GetType().GetField("forceLandforms", Any);
        FieldInfo? climates = maps?.GetType().GetField("forceClimate", Any);
        MethodInfo? landform = Method("ForceLandform", landforms);
        MethodInfo? upheaval = Method("ForceNoUpheavel", landforms);
        MethodInfo? climate = Method("ForceClimate", climates);
        return maps == null || landforms == null || climates == null || landform == null || upheaval == null || climate == null
            ? null
            : new WatershedsForcedPlaces(maps, landforms, climates, landform, upheaval, climate);

        MethodInfo? Method(string name, FieldInfo? places)
            => places is { FieldType: { IsGenericType: true } list }
                ? maps!.GetType().GetMethod(name, Any, [typeof(IntDataMap2D), typeof(int), typeof(int), typeof(int), typeof(int), list.GetGenericArguments()[0]])
                : null;
    }

    public void Paint(RegionMapKind kind, IntDataMap2D map, int regionX, int regionZ, int regionSize)
    {
        // The paddings are those its OnMapRegionGen passes: the landform map's for the climate map too.
        (FieldInfo? places, MethodInfo? force, int padding) = kind switch
        {
            RegionMapKind.Landform => (this.landforms, this.forceLandform, TerraGenConfig.landformMapPadding),
            RegionMapKind.Upheaval => (this.landforms, this.forceNoUpheaval, map.TopLeftPadding),
            RegionMapKind.Climate => (this.climates, this.forceClimate, TerraGenConfig.landformMapPadding),
            _ => ((FieldInfo?)null, (MethodInfo?)null, 0),
        };
        if (places == null || force == null)
            return;

        foreach (object place in this.All(places))
            _ = force.Invoke(this.maps, [map, regionX, regionZ, padding, regionSize, place]);
    }

    /// <summary>Every place, for the module's fingerprint.</summary>
    public string Fingerprint()
    {
        return string.Join(";", this.All(this.landforms).Select(place => $"{Value(place, "LandformCode")}@{At(place)}")
            .Concat(this.All(this.climates).Select(place => $"{Value(place, "Climate")}@{At(place)}")));

        static object? Value(object place, string name) => place.GetType().GetField(name, Any)?.GetValue(place);
        static string At(object place)
            => string.Create(CultureInfo.InvariantCulture, $"{(Value(place, "CenterPos") as BlockPos)?.X},{(Value(place, "CenterPos") as BlockPos)?.Z},{Value(place, "Radius")}");
    }

    private object[] All(FieldInfo places) => [.. ((IEnumerable)places.GetValue(this.maps)!).Cast<object>()];
}
