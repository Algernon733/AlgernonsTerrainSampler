#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using AlgernonsTerrainSampler.Modules;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Supported.Watersheds;

/// <summary>
/// Watersheds, which has a sampler of its own for its land before its streams: the sampler asks that. Its own streams
/// are left out, because they depend on what has been generated already. So is the forest it plants along their banks: it
/// raises the region's forest map there while it generates a chunk, so tools/worldcheck finds that map not the same near one.
/// </summary>
/// <remarks>
/// The files beside this one each mend one difference between what Watersheds answers and what it generates:
/// <see cref="WatershedsSeaFloor"/>, <see cref="WatershedsRivers"/>, <see cref="WatershedsSlopeSeed"/> and
/// <see cref="WatershedsForcedPlaces"/>; <see cref="WatershedsThreads"/>
/// sees to its being asked from several threads. Were Watersheds to register a module of its own, all of them could go.
/// </remarks>
internal sealed class WatershedsModule : TerrainModule
{
    private const string GenTerraType = "Watersheds.WorldGen.Terrain.WatershedsGenTerra";

    private Found? found;
    private Exception? failure;

    public override string Name => "Watersheds";

    /// <summary>What was found in it before its generators started, and changed.</summary>
    internal sealed record Found(
        System.Func<int, int, int> Height,
        System.Func<int, int, TerrainColumnSample>? Column,
        System.Func<int, int, int>? ErodedHeight,
        WatershedsRivers? Rivers,
        bool AnyThread);

    public override void BeforeGenerators(ModuleWorld world)
    {
        if (world.FindMod("watersheds") == null)
            return;

        try
        {
            this.found = this.Find(world);
        }
        catch (Exception ex)
        {
            // Said when it is opened, so that the world is not taken for one the sampler knows.
            this.failure = ex;
        }
    }

    public override WorldTerrain? Open(ModuleWorld world)
        => this.failure != null ? throw new InvalidOperationException(this.failure.Message, this.failure)
            : this.found == null ? null
            : new WatershedsTerrain(world, this.found);

    public override void Close()
    {
        this.found?.Rivers?.Dispose();
        this.found = null;
        this.failure = null;
        WatershedsSeaFloor.Remove();
        WatershedsSlopeSeed.Remove();
        WatershedsStreamLoops.Remove();
        WatershedsThreads.Remove();
    }

    private Found Find(ModuleWorld world)
    {
        ModSystem genTerra = ModuleWorld.Need(world.FindSystem(GenTerraType), GenTerraType);
        Type type = genTerra.GetType();
        MethodInfo height = ModuleWorld.Need(type.GetMethod("GetPreWatershedsBlockColumnHeight", BindingFlags.Public | BindingFlags.Instance), "GetPreWatershedsBlockColumnHeight");
        MethodInfo? column = type.GetMethod("SamplePreWatershedsColumn", BindingFlags.Public | BindingFlags.Instance);
        System.Func<int, int, int> heightOf = WatershedsCalls.Height(genTerra, height);
        System.Func<int, int, TerrainColumnSample>? columnOf = column == null ? null : WatershedsCalls.Column(genTerra, column);
        System.Func<int, int, int>? eroded = WatershedsSeaFloor.ErodedHeight(genTerra);

        bool anyThread = WatershedsThreads.Safe(type.Assembly);
        Mend(() => anyThread &= WatershedsThreads.GuardForests(type.Assembly), ex =>
        {
            anyThread = false;
            return $"its forest maps could not be kept apart from the samples, so it is sampled on the main thread, slowly. {ex}";
        });

        Mend(() =>
        {
            if (!WatershedsSlopeSeed.Install(type.Assembly))
                world.Warn("this version seeds its erosion in a way the sampler does not know, so far terrain may have to be made again each time the world is opened.");
        }, ex => $"its erosion could not be made the same each time the world is opened, so far terrain may have to be made again. {ex}");

        Mend(() =>
        {
            if (!WatershedsStreamLoops.Install(type.Assembly))
                world.Warn("this version settles its streams in a way the sampler does not know, so two streams that wait for each other can still stop the server.");
        }, ex => $"two of its streams that wait for each other can still stop the server. {ex}");

        Mend(() => WatershedsSeaFloor.Install(type.Assembly), ex => $"its sea floor could not be corrected, so in dry seas it is sampled too high. {ex}");

        WatershedsRivers? rivers = null;
        Mend(() => rivers = WatershedsRivers.TryCreate(world.Api, type.Assembly), ex => $"the rivers in its land could not be corrected, so their beds are sampled some blocks too low. {ex}");
        return new Found(heightOf, columnOf, eroded, rivers, anyThread);

        // Each of these is worth having without the others.
        void Mend(System.Action step, System.Func<Exception, string> without)
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                world.Warn(without(ex));
            }
        }
    }
}

internal sealed class WatershedsTerrain : WorldTerrain, ISamplesColumns, IMakesMaps, IPaintsMaps
{
    private readonly ModuleWorld world;
    private readonly WatershedsModule.Found found;
    private readonly ModSystem? maps;
    private readonly WatershedsForcedPlaces? forced;
    private readonly string version;
    private readonly System.Func<int, int, int> height;
    private bool anyThread;

    public WatershedsTerrain(ModuleWorld world, WatershedsModule.Found found)
    {
        this.world = world;
        this.found = found;
        this.height = found.ErodedHeight ?? found.Height;
        this.anyThread = found.AnyThread;
        this.maps = world.FindSystem("Watersheds.WorldGen.GenMapsReplacement.WatershedsGenMaps");
        this.forced = WatershedsForcedPlaces.TryCreate(this.maps);
        this.version = $"watersheds {world.FindMod("watersheds")?.Info.Version}{(found.Column == null ? " heights only" : "")} {Rivers.RiverTerrain.IdentityOfRivers(world.Api)}";
        if (this.forced == null)
            world.Warn("this version forces the land at story structures in a way the sampler does not know, so the maps near them are not the world's; the heights are.");

        // Its generators have just been made, or made again (/wgen regen): its systems start before the sampler's.
        _ = WatershedsThreads.SeparateClimateNoise(this.maps);
    }

    public override string Fingerprint => $"{this.version} {this.forced?.Fingerprint()}";

    public override bool AnyThread => this.anyThread;

    public List<XZ>? RequiredLand
        => this.maps?.GetType().GetField("requireLandAt", BindingFlags.Public | BindingFlags.Instance)?.GetValue(this.maps) is List<XZ> { Count: > 0 } places ? places : null;

    public override void Settled()
    {
        if (this.anyThread && !WatershedsThreads.SeparateClimateNoise(this.maps))
        {
            this.anyThread = false;
            this.world.Warn("this version has map generators the sampler does not know, so it is sampled on the main thread, slowly.");
        }
    }

    // It stops vanilla's GenMaps from starting and runs a class of its own in its place, with generators under the same names.
    public MapLayerBase? Generator(RegionMapKind kind)
    {
        string? field = kind switch
        {
            RegionMapKind.Climate => "climateGen",
            RegionMapKind.Upheaval => "upheavelGen",
            RegionMapKind.Ocean => "oceanGen",
            RegionMapKind.Forest => "forestGen",
            RegionMapKind.Shrubs => "bushGen",
            RegionMapKind.Landform => "landformsGen",
            _ => null,
        };
        return field == null ? null : this.maps?.GetType().GetField(field, BindingFlags.Public | BindingFlags.Instance)?.GetValue(this.maps) as MapLayerBase;
    }

    public void Paint(RegionMapKind kind, IntDataMap2D map, int regionX, int regionZ) => this.forced?.Paint(kind, map, regionX, regionZ, this.world.RegionSize);

    public TerrainColumnSample? Sample(int worldX, int worldZ)
    {
        if (this.found.Column == null)
            return null;

        TerrainColumnSample sample = WatershedsSeaFloor.Without(this.found.Column, worldX, worldZ);
        int before = this.found.ErodedHeight == null ? sample.Height : WatershedsSeaFloor.Without(this.found.ErodedHeight, worldX, worldZ);
        return sample with { Height = this.Finish(worldX, worldZ, before) };
    }

    public int Height(int worldX, int worldZ) => this.Finish(worldX, worldZ, WatershedsSeaFloor.Without(this.height, worldX, worldZ));

    // What the world generator still does to a height Watersheds has just answered: a river's bed is cut, or a dry sea floor raised.
    private int Finish(int worldX, int worldZ, int height)
        => this.found.Rivers?.HeightInChannel(worldX, worldZ) ?? (WatershedsSeaFloor.Active ? this.world.RaiseSeaFloor(worldX, worldZ, height) : height);
}
