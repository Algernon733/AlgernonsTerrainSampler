#nullable enable
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Supported.Watersheds;

/// <summary>
/// The beds of the Rivers mod's rivers in a world Watersheds makes. Watersheds' world generation cuts them by one rule
/// (<c>RiversCompatibility.GetCarveRange</c>) and its own column sampler by another, without the blocks Rivers raises its
/// water by, so in a river its answer is about eight blocks too low. Here a column in a river gets the first.
/// </summary>
internal sealed class WatershedsRivers : IDisposable
{
    private const string HarmonyId = "algernonsterrainsampler.watersheds.rivers";
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    // The last height Watersheds worked out on this thread before it cut a river into it.
    [ThreadStatic]
    private static int uncut;

    private readonly int mapSizeY;
    private readonly Harmony harmony = new(HarmonyId);
    private readonly MethodInfo riverAt;
    private readonly FieldInfo inChannel;
    private readonly FieldInfo bankFactor;
    private readonly MethodInfo carveRange;
    private readonly Type influence;
    private readonly FieldInfo influenceBank;

    private WatershedsRivers(Assembly watersheds, int mapSizeY)
    {
        this.mapSizeY = mapSizeY;
        Type terrain = Need(watersheds.GetType("Watersheds.WorldGen.Terrain.TerrainGenerationLib"), "TerrainGenerationLib");
        this.riverAt = Need(terrain.GetMethod("GetRiverTerrainInfluenceAt", Any), "GetRiverTerrainInfluenceAt");
        this.inChannel = Need(this.riverAt.ReturnType.GetField("IsInsideChannel"), "IsInsideChannel");
        this.bankFactor = Need(this.riverAt.ReturnType.GetField("BankFactor"), "BankFactor");
        this.carveRange = Need(watersheds.GetType("Watersheds.Patches.RiversCompatibility")?.GetMethod("GetCarveRange", Any), "GetCarveRange");
        this.influence = this.carveRange.GetParameters()[0].ParameterType.GetElementType()!;
        this.influenceBank = Need(this.influence.GetField("BankFactor"), "BankFactor");
        _ = this.harmony.Patch(
            Need(terrain.GetMethods(Any).SingleOrDefault(method => method.Name == "CalculateColumnHeight" && method.ReturnType == typeof(int)), "CalculateColumnHeight"),
            postfix: new HarmonyMethod(typeof(WatershedsRivers), nameof(Note)));
    }

    /// <summary>For this world, or null when Watersheds makes it without Rivers.</summary>
    public static WatershedsRivers? TryCreate(ICoreServerAPI api, Assembly watersheds)
        => watersheds.GetType("Watersheds.WatershedsMod")?.GetProperty("IsRiversLoaded", Any)?.GetValue(null) is true
            ? new WatershedsRivers(watersheds, api.WorldManager.MapSizeY)
            : null;

    /// <summary>
    /// The height of a column in a river, or null when it is in none. Ask right after Watersheds has been asked for the
    /// column, on the same thread.
    /// </summary>
    public int? HeightInChannel(int worldX, int worldZ)
    {
        int land = uncut;
        object[] at = new object[this.riverAt.GetParameters().Length];
        Array.Fill(at, false);
        (at[0], at[1]) = (worldX, worldZ);
        object river = this.riverAt.Invoke(null, at)!;
        if (this.inChannel.GetValue(river) is not true)
            return null;

        object column = Activator.CreateInstance(this.influence)!;
        this.influenceBank.SetValue(column, this.bankFactor.GetValue(river));
        object[] range = [column, TerraGenConfig.seaLevel, this.mapSizeY, 0, 0];
        _ = this.carveRange.Invoke(null, range);
        (int bed, int roof) = ((int)range[3], (int)range[4]);

        // A river under higher land leaves the land's height alone, and so does one above it.
        return land >= bed && land < roof ? Math.Max(bed - 1, 0) : land;
    }

    public void Dispose() => this.harmony.UnpatchAll(HarmonyId);

    private static void Note(int __result) => uncut = __result;

    private static T Need<T>(T? found, string name)
        where T : class
        => found ?? throw new MissingMemberException("Watersheds", name);
}
