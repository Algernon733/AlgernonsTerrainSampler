#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace AlgernonsTerrainSampler.Supported.Watersheds;

/// <summary>
/// Keeps Watersheds from asking for ever about a stream that waits for the answer to that very question.
///
/// Before a stream gives way to a stronger one, Watersheds settles every stream through the chunk the stronger one drains in.
/// Where the weaker one runs through that chunk too, and comes before the stronger, it starts on the weaker again, and again,
/// until the stack is full and the server is gone. Which streams meet depends on the erosion. That used to differ from one
/// start of the game to the next, so the next start was mostly fine; with <see cref="WatershedsSlopeSeed"/> it is the same every
/// time, and such a world would stop at the same place at each start. A stream that waits is passed over here: the
/// stronger one gets its turn, and the one that waited then goes on with the answer it asked for. Nothing else changes, as without this
/// the server never got past such a place.
/// </summary>
internal static class WatershedsStreamLoops
{
    private const string HarmonyId = "algernonsterrainsampler.watersheds.streamloops";
    private const string Stages = "Watersheds.WorldGen.WatershedGenerationPipeline.MainStreamValidationStages";
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    // Its largest streams never ask about one another.
    private static readonly string[] sizes = ["Small", "Large"];

    [ThreadStatic]
    private static List<object>? waiting;

    private static Harmony? harmony;

    /// <summary>Whether this version settles its streams as expected, and so is guarded now. To be called before the world generation starts.</summary>
    public static bool Install(Assembly watersheds)
    {
        Remove();
        (MethodInfo? Validate, MethodInfo? Resolve)[] stages = [.. sizes
            .Select(size => watersheds.GetType($"{Stages}.{size}.{size}MainStreamValidationStage"))
            .Select(stage => (stage?.GetMethod("ValidateMainStream", Any), stage?.GetMethod("ResolveConflictsAndFinalize", Any)))];
        if (stages.Any(stage => stage.Validate?.GetParameters().Length != 1 || stage.Validate.ReturnType != typeof(bool) || !(stage.Resolve?.GetParameters().Length > 0)))
            return false;

        Harmony patches = new(HarmonyId);
        harmony = patches;
        foreach ((MethodInfo? validate, MethodInfo? resolve) in stages)
        {
            _ = patches.Patch(resolve, prefix: new HarmonyMethod(typeof(WatershedsStreamLoops), nameof(Wait)), finalizer: new HarmonyMethod(typeof(WatershedsStreamLoops), nameof(Done)));
            _ = patches.Patch(validate, prefix: new HarmonyMethod(typeof(WatershedsStreamLoops), nameof(PassOver)));
        }

        return true;
    }

    public static void Remove()
    {
        harmony?.UnpatchAll(HarmonyId);
        harmony = null;
    }

    private static void Wait(object __0, out bool __state)
    {
        (waiting ??= []).Add(__0);
        __state = true;
    }

    // A finalizer, so that an exception leaves nothing waiting on this thread; and only what was added, should another patch have skipped the above.
    private static void Done(bool __state)
    {
        if (__state)
            waiting!.RemoveAt(waiting.Count - 1);
    }

    private static bool PassOver(object __0, ref bool __result)
    {
        if (waiting == null || !waiting.Any(stream => ReferenceEquals(stream, __0)))
            return true;

        __result = true;
        return false;
    }
}
