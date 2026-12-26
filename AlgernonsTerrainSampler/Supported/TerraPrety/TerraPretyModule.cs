#nullable enable
using System;
using System.Reflection;
using AlgernonsTerrainSampler.Modules;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Supported.TerraPrety;

/// <summary>
/// What Terra Prety changes in the height arithmetic of vanilla's <c>GenTerra</c>, for the sampler to do the same. Its map
/// generators need nothing here: <see cref="GenMapsSubstitutions.SamplerGenMaps"/> follows those as it does any mod's.
/// </summary>
/// <remarks>
/// Terra Prety patches methods, so none of this shows in a generator's type or output:
/// <list type="bullet">
/// <item>the land is made as for a world 64 blocks lower: the noise scale, the octave count and the ocean's depth;</item>
/// <item>a region's upheaval map is replaced by the uplift its landform layer works out for its mountain ranges, at the
/// landform map's scale and padding, and is added to the height distortion as it is, without vanilla's noise;</item>
/// <item>the sea floor of dry places is not raised;</item>
/// <item>the land near a story place is not the flat ground the place asks for. Terra Prety looks the region's landforms up
/// while the region is made, which puts them where <c>GenTerra</c> keeps them, and the game flattens the region's map only
/// afterwards. So it is for every chunk made before the server restarts; from then on the saved map is read, flat ground
/// included, and a chunk made at a later start than its region has that. The sampler answers for the former: a region is made
/// with the first of its chunks, so that is nearly all of the land. With Rivers it is the flat ground after all: Rivers has a
/// generator of its own, which keeps its own landforms (<see cref="RunningModules.BuildsBeforeForcedPlaces"/>).</item>
/// </list>
/// The landforms' own thresholds need nothing: the sampler loads them through <c>LandformVariant.Init</c>, which is patched.
/// </remarks>
internal sealed class TerraPretyModule : TerrainModule
{
    /// <summary>Raised when the sampler's answers for the same Terra Prety change, so that tiles kept from before go.</summary>
    private const string Revision = "3";

    private const string LandformLayerType = "TerraPrety.LandformHeights.MapLayerLandformsSmooth";
    private const string LandformNoiseType = "TerraPrety.LandformHeights.LandformHeightNoise";
    private const string UpheavalHandlerType = "TerraPrety.ContinentalUpheaval.ContinentalUpheavalHandler";

    public override string Name => "Terra Prety";

    public override WorldTerrain? Open(ModuleWorld world)
    {
        if (world.FindSystem("TerraPrety.TerraPretyModSystem") is not { } system)
            return null;

        Assembly assembly = system.GetType().Assembly;
        object loweredBy = ModuleWorld.Need(system.GetType().GetField("NumBlocksLowerWorldBy", BindingFlags.Public | BindingFlags.Static)?.GetValue(null), "NumBlocksLowerWorldBy");
        Type landformLayer = ModuleWorld.Need(assembly.GetType(LandformLayerType), LandformLayerType);
        FieldInfo landformNoise = ModuleWorld.Need(landformLayer.GetField("noiseLandforms", BindingFlags.Public | BindingFlags.Static), "noiseLandforms");
        MethodInfo upliftData = ModuleWorld.Need(assembly.GetType(LandformNoiseType)?.GetMethod("GetUpliftData", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes), "GetUpliftData");
        if (upliftData.ReturnType != typeof(IntDataMap2D))
            throw new MissingMethodException(LandformNoiseType, "GetUpliftData");

        bool looksUpEarly = assembly.GetType(UpheavalHandlerType)?.GetMethod("GetOrLoadLerpedLandformMapFromRegion", BindingFlags.Public | BindingFlags.Static) != null;
        return new TerraPretyTerrain((int)loweredBy, landformLayer, landformNoise, upliftData, looksUpEarly, Revision + " terraprety " + world.FindMod("terraprety")?.Info.Version);
    }
}

internal sealed class TerraPretyTerrain(int loweredBy, Type landformLayer, FieldInfo landformNoise, MethodInfo upliftData, bool looksUpEarly, string fingerprint) : WorldTerrain, IChangesGenTerra
{
    public override string Fingerprint => fingerprint;

    public int LowersWorldBy => loweredBy;

    public bool LeavesSeaFloor => true;

    public bool BuildsBeforeForcedPlaces => looksUpEarly;

    /// <summary>The upheaval maps Terra Prety gives its regions, from its landform layer; null if that is another layer.</summary>
    public MapLayerBase? UpheavalFrom(MapLayerBase landforms)
        => landforms.GetType() == landformLayer ? new Uplift(landforms, landformNoise, upliftData) : null;

    /// <summary>
    /// The uplift of a region: a by-product of generating its landform map, which Terra Prety keeps for the generating
    /// thread. Asked of the method Terra Prety's own regions have it from, which Watersheds replaces along with where it is
    /// kept. Used under the landform generator's lock, as the layer behind it is.
    /// </summary>
    private sealed class Uplift(MapLayerBase landforms, FieldInfo noise, MethodInfo upliftData) : MapLayerBase(0)
    {
        public override int[] GenLayer(int xCoord, int zCoord, int sizeX, int sizeZ)
        {
            // The landform layer's own lock too: where Watersheds makes the world, that is the one its threads take.
            lock (landforms)
            {
                landforms.GenLayer(xCoord, zCoord, sizeX, sizeZ);
                return ((IntDataMap2D)upliftData.Invoke(noise.GetValue(null), null)!).Data;
            }
        }
    }
}
