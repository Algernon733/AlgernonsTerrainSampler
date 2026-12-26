#nullable enable
using System.Collections.Generic;
using AlgernonsTerrainSampler.Modules;
using AlgernonsTerrainSampler.Supported.AlpineStory;
using AlgernonsTerrainSampler.Supported.Earth;
using AlgernonsTerrainSampler.Supported.RealisticWorlds;
using AlgernonsTerrainSampler.Supported.RiverAtlas;
using AlgernonsTerrainSampler.Supported.Rivers;
using AlgernonsTerrainSampler.Supported.TerraPrety;
using AlgernonsTerrainSampler.Supported.Watersheds;

namespace AlgernonsTerrainSampler.Supported;

/// <summary>
/// The mods the sampler follows by itself, each in a folder of its own beside this file. A new one goes in here: one line,
/// and its folder.
/// </summary>
internal static class SupportedMods
{
    public static IEnumerable<TerrainModule> Modules() =>
    [
        new WatershedsModule(),
        new RiversModule(),
        new RiverGenModule(),
        new TerraPretyModule(),
        new RiverAtlasModule(),
        new AlpineStoryModule(),
        new EarthModule(),
        new RealisticWorldsModule(),
    ];
}
