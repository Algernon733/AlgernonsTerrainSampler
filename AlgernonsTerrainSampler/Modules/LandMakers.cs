#nullable enable
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Modules;

/// <summary>
/// The part of a mod that has taken <c>GenTerra</c>'s place and leaves this world to it all the same: nobody need look for who
/// builds the land behind it, but another mod before it may.
/// </summary>
internal interface ILeavesTheLand
{
    Assembly Mod { get; }
}

/// <summary>
/// Which mod builds this world's land. A mod that builds it in place of vanilla's <c>GenTerra</c>, or over it, and that
/// the sampler does not know, would have every sample wrong; it is better to say so than to draw a world that is not there.
/// </summary>
internal static class LandMakers
{
    // Mods that ask the sampler for its heights and put their own in their place, by the patches they make to it.
    private static readonly string[] answerForTheSampler = ["terraloom.algernonsterrainsampler-integration", "vsterraindiffusion.terrainsampler"];

    /// <summary>The name of a mod whose land the sampler cannot sample, or null when it knows whose land it is.</summary>
    public static string? Unknown(ICoreServerAPI api, RunningModules modules)
    {
        // Whoever answers in the sampler's place answers for all of it.
        if (AnsweredByAnother())
            return null;

        // A mod the sampler has a module for, and that the module could not make sense of or that there was no room for.
        if (modules.Unknown.Count > 0)
            return modules.Unknown[0];

        if (modules.KnowTheLand)
            return null;

        List<ChunkColumnGenerationDelegate>? handlers = api.Event?.GetRegisteredWorldGenHandlers("standard")?.OnChunkColumnGen[(int)EnumWorldGenPass.Terrain];
        if (handlers == null)
            return null;

        Type[] makers = [.. handlers.Select(handler => handler.Target?.GetType() ?? handler.Method.DeclaringType).OfType<Type>()];
        if (makers.Contains(typeof(GenTerra)))
            return null;

        // Whoever comes first builds the land; the rest dress it.
        Type? first = makers.FirstOrDefault(maker => maker.Assembly != typeof(GenTerra).Assembly);
        ILeavesTheLand[] leave = [.. modules.All.Select(module => module.Terrain).OfType<ILeavesTheLand>()];
        if (first == null ? leave.Length > 0 : leave.Any(terrain => terrain.Mod == first.Assembly))
            return null;

        return first == null ? "a mod" : NameOf(api, first.Assembly);
    }

    private static string NameOf(ICoreServerAPI api, Assembly mod)
        => api.ModLoader.Mods.FirstOrDefault(m => m.Systems.Any(system => system.GetType().Assembly == mod))?.Info?.Name ?? mod.GetName().Name ?? "a mod";

    /// <summary>
    /// The mods that have patched <c>GenTerra</c>. Whether they change the land by it nobody can tell from here, so this is only
    /// said to whoever asks.
    /// </summary>
    public static string[] Patchers(ICoreServerAPI api)
        => [.. AccessTools.GetDeclaredMethods(typeof(GenTerra)).Select(Harmony.GetPatchInfo).Where(patches => patches != null)
            .SelectMany(patches => (IEnumerable<Patch>)[.. patches.Prefixes, .. patches.Postfixes, .. patches.Transpilers, .. patches.Finalizers])
            .Select(patch => patch.PatchMethod.DeclaringType?.Assembly).OfType<Assembly>().Distinct()
            .Where(mod => mod != typeof(LandMakers).Assembly).Select(mod => NameOf(api, mod)).Order(StringComparer.OrdinalIgnoreCase)];

    private static bool AnsweredByAnother()
    {
        MethodInfo? sample = AccessTools.Method(typeof(TerrainSamplerGenTerra), nameof(TerrainSamplerGenTerra.SampleColumn), [typeof(WorldMapCoordinate), typeof(int?)]);
        return sample != null && Harmony.GetPatchInfo(sample)?.Prefixes.Any(patch => answerForTheSampler.Contains(patch.owner)) == true;
    }
}
