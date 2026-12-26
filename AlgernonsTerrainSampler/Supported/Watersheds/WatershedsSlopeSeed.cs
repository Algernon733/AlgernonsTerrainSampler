#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace AlgernonsTerrainSampler.Supported.Watersheds;

/// <summary>
/// Gives the slopes behind Watersheds' erosion the same sample places in every process.
///
/// Watersheds picks those places by a random generator seeded with <c>HashCode.Combine</c> of the world's seed and the
/// place, and .NET salts that hash anew each time a program starts. So the eroded land came out a block higher or lower on
/// a few columns in a hundred from one start of the game to the next, in what the world generation made and in what it
/// answered here; and the tile cache, which checks some columns at every start, was thrown away at most of them. This puts a
/// hash of the same numbers without the salt in its place, for the world generation and the samples alike, so that
/// chunks and tiles made on different days agree. Which places it picks was never the same twice, so no world depends on one.
/// </summary>
internal static class WatershedsSlopeSeed
{
    private const string HarmonyId = "algernonsterrainsampler.watersheds.slopeseed";
    private const string TypeName = "Watersheds.WorldGen.Terrain.MultiResolutionSlopeCalculator";
    private const string MethodName = "GeneratePseudoRandomSamplePositions";

    private static readonly MethodInfo Salted = typeof(HashCode).GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(method => method.Name == nameof(HashCode.Combine) && method.GetGenericArguments().Length == 4)
        .MakeGenericMethod(typeof(int), typeof(int), typeof(int), typeof(int));

    private static Harmony? harmony;

    /// <summary>
    /// Whether slopes are the same in every process now: true too for a version that has no such seed. To be called before
    /// the world generation starts.
    /// </summary>
    public static bool Install(Assembly watersheds)
    {
        Remove();
        MethodInfo? places = watersheds.GetType(TypeName)?.GetMethod(MethodName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        if (places == null || !PatchProcessor.GetOriginalInstructions(places).Any(instruction => instruction.Calls(Salted)))
            return places == null || !PatchProcessor.GetOriginalInstructions(places).Any(instruction => instruction.operand is MethodBase { DeclaringType: { } type } && type == typeof(HashCode));

        Harmony patches = new(HarmonyId);
        _ = patches.Patch(places, transpiler: new HarmonyMethod(typeof(WatershedsSlopeSeed), nameof(Unsalt)));
        harmony = patches;
        return true;
    }

    public static void Remove()
    {
        harmony?.UnpatchAll(HarmonyId);
        harmony = null;
    }

    private static IEnumerable<CodeInstruction> Unsalt(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo ours = typeof(WatershedsSlopeSeed).GetMethod(nameof(Seed), BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.Calls(Salted))
                instruction.operand = ours;

            yield return instruction;
        }
    }

    /// <summary>The numbers mixed one after another, each bit reaching all of the result (MurmurHash3's steps).</summary>
    internal static int Seed(int worldSeed, int chunkX, int chunkZ, int chunkSize)
    {
        unchecked
        {
            uint hash = 0;
            foreach (int number in (ReadOnlySpan<int>)[worldSeed, chunkX, chunkZ, chunkSize])
            {
                uint k = (uint)number * 0xCC9E2D51u;
                hash ^= uint.RotateLeft(k, 15) * 0x1B873593u;
                hash = (uint.RotateLeft(hash, 13) * 5u) + 0xE6546B64u;
            }

            hash = (hash ^ (hash >> 16)) * 0x85EBCA6Bu;
            hash = (hash ^ (hash >> 13)) * 0xC2B2AE35u;
            return (int)(hash ^ (hash >> 16));
        }
    }
}
