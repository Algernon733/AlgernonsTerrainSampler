#nullable enable
using System;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Supported.Watersheds;

/// <summary>
/// Whether Watersheds may be sampled from the tile workers.
///
/// Watersheds samples its terrain itself, from several worker threads of its own at once and beside the world generation
/// (its <c>WorkCoordinator</c>), through the methods this sampler calls. For that each thread has its own chunk contexts and
/// scratch, its caches are locked or concurrent, and every use of a map generator is under that generator's lock, which
/// this sampler takes too (<see cref="Mapping.ThreadSafeRegionCache"/>). Read in 7.0.6; a version is judged by whether it has
/// those parts, not by its number.
///
/// Two things those locks leave open. The climate and landform generators have a lock each but share one climate noise,
/// which keeps its place while it generates: <see cref="SeparateClimateNoise"/> closes that. And the world generation gives
/// the forest and shrub generators a region's climate before it takes their lock, so a sample taken in between leaves the
/// region with a forest grown from another region's climate: <see cref="GuardForests"/> closes that one, which the main
/// thread's samples were open to as well.
/// </summary>
internal static class WatershedsThreads
{
    /// <summary>Set to 1, Watersheds is sampled on the main thread as before 2.0.0-dev.5, for comparing.</summary>
    public const string Switch = "VS_RTX_WATERSHEDS_MAIN_THREAD";

    private const string HarmonyId = "algernonsterrainsampler.watersheds.forests";
    private const string GenMapsTypeName = "Watersheds.WorldGen.GenMapsReplacement.WatershedsGenMaps";

    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    public static bool Safe(Assembly watersheds)
        => Environment.GetEnvironmentVariable(Switch) != "1"
            && watersheds.GetType("Watersheds.WorldGen.WatershedGenerationPipeline.WorkQueue.WorkCoordinator.WorkCoordinator") != null
            && watersheds.GetType("Watersheds.WorldGen.Mapping+ThreadSafeRegionCache") != null
            && PerThread(watersheds.GetType("Watersheds.WorldGen.Terrain.TerrainGenerationLib")?.GetField("contextCache", Any)?.FieldType)
            && PerThread(watersheds.GetType("Watersheds.WorldGen.Terrain.WatershedsGenTerra")?.GetProperty("TempDataThreadLocal", Any)?.PropertyType);

    private static Harmony? harmony;
    private static FieldInfo? forests, shrubs;

    /// <summary>
    /// Has Watersheds' world generation hold the forest and shrub generators' locks for the whole of a map region, from
    /// before it gives them the region's climate. Whoever samples holds one of them for one map and takes no other lock
    /// meanwhile, so nothing can wait in a circle. False when the method or the generators are not as expected.
    /// </summary>
    public static bool GuardForests(Assembly watersheds)
    {
        Remove();
        Type? maps = watersheds.GetType(GenMapsTypeName);
        MethodInfo? region = maps?.GetMethod("OnMapRegionGen", Any);
        forests = maps?.GetField("forestGen", Any);
        shrubs = maps?.GetField("bushGen", Any);
        if (region == null || region.IsStatic || forests == null || shrubs == null)
            return false;

        Harmony patches = new(HarmonyId);
        _ = patches.Patch(
            region,
            prefix: new HarmonyMethod(typeof(WatershedsThreads), nameof(BeforeRegion)),
            finalizer: new HarmonyMethod(typeof(WatershedsThreads), nameof(AfterRegion)));
        harmony = patches;
        return true;
    }

    public static void Remove()
    {
        harmony?.UnpatchAll(HarmonyId);
        harmony = null;
    }

    private static void BeforeRegion(object __instance, out (object? Forests, object? Shrubs) __state)
    {
        __state = (forests!.GetValue(__instance), shrubs!.GetValue(__instance));
        if (__state.Forests != null)
            Monitor.Enter(__state.Forests);
        if (__state.Shrubs != null)
            Monitor.Enter(__state.Shrubs);
    }

    // A finalizer, so that the locks are let go after an exception too.
    private static void AfterRegion((object? Forests, object? Shrubs) __state)
    {
        if (__state.Shrubs != null)
            Monitor.Exit(__state.Shrubs);
        if (__state.Forests != null)
            Monitor.Exit(__state.Forests);
    }

    /// <summary>
    /// Gives Watersheds' landform generator a climate noise of its own, a copy of the one the climate generator has too, so
    /// that each is whole under its own lock. What a climate noise answers for a place depends on the place and the seed
    /// alone, so neither generator's maps change, and doing it twice does nothing more. To be called once the world
    /// generators have started and before the game's chunk threads. False when the generator is not as expected.
    /// </summary>
    public static bool SeparateClimateNoise(ModSystem? watershedsGenMaps)
    {
        object? landforms = watershedsGenMaps?.GetType().GetField("landformsGen", Any)?.GetValue(watershedsGenMaps);
        if (landforms == null || NoiseField(landforms) is not { } noise)
            return false;

        noise.SetValue(landforms, typeof(object).GetMethod("MemberwiseClone", Any)!.Invoke(noise.GetValue(landforms), null));
        return true;
    }

    private static FieldInfo? NoiseField(object layer)
    {
        for (Type? type = layer.GetType(); type != null; type = type.BaseType)
        {
            foreach (FieldInfo field in type.GetFields(Any | BindingFlags.DeclaredOnly))
            {
                if (!field.IsStatic && typeof(NoiseClimate).IsAssignableFrom(field.FieldType) && field.GetValue(layer) != null)
                    return field;
            }
        }

        return null;
    }

    private static bool PerThread(Type? type) => type is { IsGenericType: true } && type.GetGenericTypeDefinition() == typeof(ThreadLocal<>);
}
