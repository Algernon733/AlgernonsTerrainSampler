#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Terrain;

/// <summary>
/// The landforms at a place and how much of each, as the game's <c>LerpedWeightedIndex2DMap</c> answers them, without the
/// two dictionaries, the sorted one and the three arrays it makes for every question: a column asks once and a chunk four
/// times more, which came to 2 to 5 KB a column for the garbage collector to clear up, 40 to 90 MB a tile.
///
/// The sums are the game's own, in its order and precision, so the answers are the same to the bit. Where a mod has changed
/// one of the game's methods for it, or its field is not there, the game is asked.
/// </summary>
internal static class LandformWeights
{
    [ThreadStatic] private static WeightedIndex[]? merged;
    [ThreadStatic] private static float[]? upper;
    [ThreadStatic] private static float[]? lower;

    private const string HarmonyId = "algernonsterrainsampler.weights";

    private static volatile bool own;
    private static Harmony? harmony;

    /// <summary>Whether the sums are done here. To be settled once every mod has started, as one may change the game's method then.</summary>
    public static bool Settle()
    {
        own = false;
        try
        {
            bool changed = typeof(LerpedWeightedIndex2DMap)
                .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(method => method.Name is "get_Item" or "Lerp" or "LerpSorted")
                .Any(method => Harmony.GetPatchInfo(method)?.Owners.Any(owner => owner != HarmonyId) == true);
            own = !changed && Groups(new LerpedWeightedIndex2DMap([0], 1)).Length == 1;
        }
        catch (MissingFieldException)
        {
            // Another version of the game keeps them elsewhere: it is asked instead.
        }

        return own;
    }

    /// <summary>
    /// Has the game's method answer from these sums too, for Watersheds, which asks it four times for every chunk it samples
    /// in: in the coarsest tiles every column is in a chunk of its own, and this was half of all they made. The answers are
    /// the same, and all that is made for one is the array it is given in.
    /// </summary>
    public static void AnswerForTheGame()
    {
        if (!own || harmony != null)
            return;

        Harmony patches = new(HarmonyId);
        _ = patches.Patch(
            typeof(LerpedWeightedIndex2DMap).GetMethod("get_Item", [typeof(float), typeof(float)]),
            prefix: new HarmonyMethod(typeof(LandformWeights), nameof(Answer)));
        harmony = patches;
    }

    public static void Remove()
    {
        harmony?.UnpatchAll(HarmonyId);
        harmony = null;
    }

    private static bool Answer(LerpedWeightedIndex2DMap __instance, float x, float z, ref WeightedIndex[] __result)
    {
        __result = Sum(__instance, x, z).ToArray();
        return false;
    }

    /// <summary>
    /// The landforms at a place on the map, by index, with their weights. Read it before asking again on the same thread:
    /// the next answer goes in the same place.
    /// </summary>
    public static ReadOnlySpan<WeightedIndex> At(LerpedWeightedIndex2DMap map, float x, float z) => own ? Sum(map, x, z) : map[x, z];

    internal static ReadOnlySpan<WeightedIndex> Sum(LerpedWeightedIndex2DMap map, float x, float z)
    {
        int left = (int)Math.Floor(x - 0.5f);
        int top = (int)Math.Floor(z - 0.5f);
        float right = x - (left + 0.5f);
        float down = z - (top + 0.5f);
        WeightedIndex[][] groups = Groups(map);
        int first = ((top + map.topleftPadding) * map.sizeX) + left + map.topleftPadding;
        WeightedIndex[] topLeft = groups[first], topRight = groups[first + 1], bottomLeft = groups[first + map.sizeX], bottomRight = groups[first + map.sizeX + 1];

        int most = topLeft.Length + topRight.Length + bottomLeft.Length + bottomRight.Length;
        if (merged == null || merged.Length < most)
        {
            merged = new WeightedIndex[Math.Max(16, most * 2)];
            upper = new float[merged.Length];
            lower = new float[merged.Length];
        }

        WeightedIndex[] all = merged;
        float[] above = upper!, below = lower!;
        int count = 0;
        Add(topLeft, 1f - right, all, above, below, ref count);
        Add(topRight, right, all, above, below, ref count);
        Add(bottomLeft, 1f - right, all, below, above, ref count);
        Add(bottomRight, right, all, below, above, ref count);

        // Few at a time, and in the order of their indices, as the sums over them are done in that order.
        for (int i = 0; i < count; i++)
        {
            WeightedIndex next = new() { Index = all[i].Index, Weight = ((1f - down) * above[i]) + (down * below[i]) };
            int at = i;
            for (; at > 0 && all[at - 1].Index > next.Index; at--)
                all[at] = all[at - 1];
            all[at] = next;
        }

        return all.AsSpan(0, count);
    }

    private static void Add(WeightedIndex[] group, float share, WeightedIndex[] all, float[] row, float[] otherRow, ref int count)
    {
        foreach (WeightedIndex one in group)
        {
            int at = 0;
            while (at < count && all[at].Index != one.Index)
                at++;
            if (at == count)
            {
                all[count].Index = one.Index;
                row[count] = otherRow[count] = 0f;
                count++;
            }

            row[at] += share * one.Weight;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "groups")]
    private static extern ref WeightedIndex[][] Groups(LerpedWeightedIndex2DMap map);
}
