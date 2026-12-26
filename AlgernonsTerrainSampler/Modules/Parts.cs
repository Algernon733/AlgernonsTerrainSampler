#nullable enable
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.ServerMods;
using Vintagestory.ServerMods.NoObf;

namespace AlgernonsTerrainSampler.Modules;

// The parts a mod can have in a world's land. A WorldTerrain implements the ones that are its mod's; the first four are for
// most mods, the rest for those that change or replace the game's own generators.
//
// How the sampler puts a column together:
//
//   1. a region's maps, from the generators (IMakesMaps), painted over (IPaintsMaps)
//   2. the height: ISamplesColumns, or else IBuildsLand, or else vanilla's own (with IChangesGenTerra and ICutsRivers)
//   3. IReshapesLand, over what 2 came to
//   4. a dry sea floor raised, as the game does it last
//   5. the rock at that height: INamesRock, or else the game's strata
//
// An answer of ISamplesColumns is complete: 3 and 4 are left to it, and a module that reshapes the land beside it cannot be
// followed.
//
// IChangesGenTerra, ICutsRivers and IMakesMaps are cut to the mods that have them today, and may still change within 2.x: the
// compiler says so (SAMPLER001) to whoever uses one, who can switch that off and stay in touch. The others are settled.

internal static class DeepParts
{
    /// <summary>What the compiler calls the use of a part that is not settled yet.</summary>
    public const string MayChange = "SAMPLER001";
}

/// <summary>Builds the land in place of the game's own generator. Only one module of a world can.</summary>
public interface IBuildsLand
{
    /// <summary>
    /// The height of the ground at a column: the highest solid block, before soil, plants, trees and structures. What
    /// <c>WorldGenTerrainHeightMap</c> has when the mod's generator is through, before the game lays its blocks on top
    /// (<c>GenBlockLayers</c>, order 0.4), which may raise a dry sea floor: see <see cref="GameRaisesSeaFloor"/>.
    /// </summary>
    int Height(int worldX, int worldZ);

    /// <summary>
    /// Whether the game goes over the height afterwards and raises the sea floor where it is dry. It does (in
    /// <c>GenBlockLayers</c>) wherever the ground lies under the sea and the mod has not taken that out; false when the height
    /// given is already the one the world ends up with there.
    /// </summary>
    bool GameRaisesSeaFloor => true;
}

/// <summary>Changes the land once it is built: craters, terraces, worn shores. Every module that does is asked, in order.</summary>
public interface IReshapesLand
{
    /// <summary>
    /// The column's height after the change, from its <paramref name="height"/> before: before the game raises a dry sea floor.
    /// </summary>
    int Reshape(int worldX, int worldZ, int height);
}

/// <summary>Writes over the maps the game keeps for each map region.</summary>
public interface IPaintsMaps
{
    /// <summary>
    /// Changes the values of a map (<c>Data</c>) as the mod changes the region's own: <c>Size</c> values a side, the first
    /// <c>TopLeftPadding</c> of them outside the region. A map made once is kept, so this is asked once a region and map, on
    /// whichever thread needs it first. The region's other maps cannot be asked for from here (<see cref="ModuleWorld.Map"/>).
    /// </summary>
    void Paint(RegionMapKind kind, IntDataMap2D map, int regionX, int regionZ);
}

/// <summary>The maps of a region that the sampler reads.</summary>
public enum RegionMapKind
{
    /// <summary>Temperature, rainfall and geologic activity, a byte each (<c>IMapRegion.ClimateMap</c>).</summary>
    Climate,

    /// <summary>How far the land is lifted (<c>UpheavelMap</c>).</summary>
    Upheaval,

    /// <summary>How deep the sea is (<c>OceanMap</c>).</summary>
    Ocean,

    /// <summary>Indices into the world's landforms (<c>LandformMap</c>).</summary>
    Landform,

    /// <summary>Forest density, 0 to 255 (<c>ForestMap</c>). Grown from the climate before anything is painted over it, as the game does.</summary>
    Forest,

    /// <summary>Shrub density, 0 to 255 (<c>ShrubMap</c>).</summary>
    Shrubs,

    /// <summary>Indices of the geologic provinces, by which the game's rock strata go (<c>GeologicProvinceMap</c>).</summary>
    Provinces,
}

/// <summary>
/// Knows what rock the land is made of where the game's own strata do not say. Not needed for a mod that changes
/// <c>worldgen/rockstrata.json</c>, or how the game fills a column (<c>GenRockStrataNew.genBlockColumn</c>): the sampler
/// follows those by itself.
/// </summary>
public interface INamesRock
{
    /// <summary>
    /// The block code of the rock under the soil at the top of a column of this height (<c>game:rock-granite</c>), or null
    /// where the game's strata decide.
    /// </summary>
    string? TopRock(int worldX, int worldZ, int height);
}

/// <summary>
/// Changes how the game's <c>GenTerra</c> works a height out, for a mod that patches it. Left out where another mod has put
/// a generator of its own in <c>GenTerra</c>'s place (<see cref="ICutsRivers"/>), as the patches are.
/// </summary>
[Experimental(DeepParts.MayChange)]
public interface IChangesGenTerra
{
    /// <summary>How many blocks lower than it is the world is taken to be for the noise's scale, its octaves and the sea's depth.</summary>
    int LowersWorldBy => 0;

    /// <summary>
    /// What a region has for an upheaval map in place of the game's: a layer at the landform map's scale and padding, made
    /// from the world's landform layer and used under its lock. Its values lift the land as they are, without the game's
    /// upheaval noise. Null for the game's own.
    /// </summary>
    MapLayerBase? UpheavalFrom(MapLayerBase landforms) => null;

    /// <summary>Whether the game's raising of dry sea floors is taken out. Holds whoever builds the land.</summary>
    bool LeavesSeaFloor => false;

    /// <summary>
    /// Whether the land is built from a region's landforms as the landform generator made them: without the flat ground the
    /// game's story places ask for, and without what is painted over the map later. The region's map itself has both.
    /// </summary>
    bool BuildsBeforeForcedPlaces => false;
}

/// <summary>
/// The rivers of a mod whose land is vanilla's but for them: near one the land is drawn towards a river landform, upheaval
/// fades, and the river's channel is cut out.
/// </summary>
[Experimental(DeepParts.MayChange)]
public interface ICutsRivers
{
    /// <summary>The seed the mod's generator makes the land from.</summary>
    int Seed { get; }

    /// <summary>The rivers that reach a chunk. From any thread.</summary>
    IRiversOfChunk ForChunk(int chunkX, int chunkZ);

    /// <summary>What is done to a column near a river once the land is made: a worn shore, say.</summary>
    int Shore(in RiverColumn river, int worldX, int worldZ, int height) => height;
}

/// <summary>The rivers that reach one chunk.</summary>
public interface IRiversOfChunk
{
    /// <summary>What they do to a column of the chunk; the default where that is nothing.</summary>
    RiverColumn At(int worldX, int worldZ);
}

/// <summary>What a river does to one column. The default is nothing.</summary>
/// <param name="Landform">The landform the land is drawn towards, or null.</param>
/// <param name="Valley">How far it is drawn, 0 to 1; upheaval fades by as much.</param>
/// <param name="Carved">Whether the river's channel goes through the column.</param>
/// <param name="Bed">The highest block of the channel's bed.</param>
/// <param name="Roof">The lowest height above the channel at which there is ground again.</param>
/// <param name="SeaFloorKept">How much of the game's raising of a dry sea floor is left here, 0 to 1.</param>
public readonly record struct RiverColumn(LandformVariant? Landform, float Valley, bool Carved, int Bed, float Roof, float SeaFloorKept)
{
    /// <summary>Blocks to the nearest river, as the mod notes it for the rest of world generation; null when none is near.</summary>
    public ushort? Distance { get; init; }

    /// <summary>Whether <paramref name="posY"/> is in the river's channel, where no ground is left.</summary>
    public bool IsChannel(int posY) => this.Carved && posY > this.Bed && posY < this.Roof;
}

/// <summary>
/// Runs map generators of its own in place of the game's <c>GenMaps</c>, which then never makes any. A mod that puts its
/// generators into <c>GenMaps</c>' own fields needs no module for that: the sampler sees them there.
/// </summary>
[Experimental(DeepParts.MayChange)]
public interface IMakesMaps
{
    /// <summary>
    /// The generator the world's maps of this kind come from, or null. Where it answers as vanilla's does, the sampler uses a
    /// copy of its own; otherwise this one, always under a lock on it.
    /// </summary>
    MapLayerBase? Generator(RegionMapKind kind);

    /// <summary>The places forced to be land (<c>GenMaps.requireLandAt</c>) in the mod's own list; null before it is filled.</summary>
    List<XZ>? RequiredLand { get; }
}

/// <summary>
/// Answers for whole columns: for a mod with a sampler of its own. The sampler passes its answers on as they are.
/// Only one module of a world can.
/// </summary>
/// <remarks>
/// When one of its two methods throws in an ordinary call, that one is not asked again until the world is opened anew, the log
/// says so, and the sampler answers in its place. The tile service stops instead, so that no tile is made of both.
/// </remarks>
public interface ISamplesColumns
{
    /// <summary>
    /// The column, but for <see cref="TerrainColumnSample.TopRock"/>, which the sampler adds; null when the mod has only a
    /// height to give (<see cref="Height"/>).
    /// </summary>
    TerrainColumnSample? Sample(int worldX, int worldZ);

    /// <summary>The height of the ground at a column, as the world ends up with it.</summary>
    int Height(int worldX, int worldZ);
}
