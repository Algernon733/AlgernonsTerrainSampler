#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace AlgernonsTerrainSampler.Supported.Rivers;

/// <summary>
/// What Rivers Extended does to the land Rivers makes, asked of its own code: valleys with a rounder side where its change
/// to them takes hold, a lower roof over channels, and shores and banks worn down once a chunk column is made.
/// </summary>
/// <remarks>
/// It also evens out the land at the edges of map regions, by how high the neighbouring chunks came out. That depends on
/// which of them exist already, so it is left out: a strip sixteen blocks wide where a height may be some blocks high.
/// </remarks>
internal sealed class RiversExtended
{
    private readonly System.Func<double, double> falloff;
    private readonly System.Func<float, float> topFactor;
    private readonly Action<IChunkColumnGenerateRequest> shore;
    private readonly double reach;
    private readonly ThreadLocal<StandInColumn> column;

    private RiversExtended(ICoreServerAPI api, Assembly mod)
    {
        // The rounder valleys are put into a part of Rivers' terrain code that has no such name in Rivers 5.0.3. The mod says
        // nothing and the land keeps the valleys Rivers gives it, so what counts is whether the change is really there.
        bool rounder = Harmony.GetAllPatchedMethods().Any(method => method.DeclaringType?.DeclaringType?.FullName == "Rivers.NewGenTerra"
            && Harmony.GetPatchInfo(method).Transpilers.Any(patch => patch.PatchMethod.DeclaringType?.FullName == "RainRiverPatch.SmoothValleyFalloffPatch"));
        this.falloff = rounder ? Method("SmoothValleyFalloffPatch", "ApplyFalloff").CreateDelegate<System.Func<double, double>>() : distance => distance;
        this.topFactor = Method("TopFactorOverridePatch", "AdjustTopFactor").CreateDelegate<System.Func<float, float>>();
        this.shore = Method("ShoreSmoothingPatch", "Postfix").CreateDelegate<Action<IChunkColumnGenerateRequest>>();
        object config = mod.GetType("RainRiverPatch.RainRiverPatchMod")?.GetProperty("Config", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? throw new MissingMemberException("RainRiverPatchMod", "Config");
        dynamic settings = config;
        this.reach = Math.Max(
            (double)settings.ShoreSmoothing.WidthBlocks + Math.Max(0.0, (double)settings.ShoreSmoothing.WidthNoiseAmplitudeBlocks),
            (double)settings.PlainBankDepression.WidthBlocks + Math.Max(0.0, (double)settings.PlainBankDepression.WidthNoiseAmplitudeBlocks));
        this.Fingerprint = mod.GetName().Name + Modules.ModuleWorld.VersionOf(api, mod) + JsonSerializer.Serialize(config, config.GetType()) + (rounder ? " rounder valleys" : "");
        this.column = new(() => new StandInColumn(api.WorldManager.MapSizeY));

        MethodInfo Method(string type, string name)
            => mod.GetType("RainRiverPatch." + type)?.GetMethod(name, BindingFlags.Public | BindingFlags.Static) ?? throw new MissingMethodException(type, name);
    }

    /// <summary>The mod and its settings, for the tile cache's identity.</summary>
    public string Fingerprint { get; }

    public static RiversExtended? TryCreate(ICoreServerAPI api)
    {
        ModSystem? mod = api.ModLoader.GetModSystem("RainRiverPatch.RainRiverPatchMod");
        return mod == null ? null : new RiversExtended(api, mod.GetType().Assembly);
    }

    public double Falloff(double distance) => this.falloff(distance);

    public float TopFactor(float factor) => this.topFactor(factor);

    /// <summary>The height of a column this far from a river once its shore is worn down.</summary>
    public int Shore(ushort distance, int worldX, int worldZ, int height)
    {
        if (distance > this.reach)
            return height;

        StandInColumn own = this.column.Value!;
        own.Set(worldX, worldZ, height, 0, distance);
        this.shore(own);
        return own.Height;
    }
}
