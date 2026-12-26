#nullable enable
using AlgernonsTerrainSampler.Modules;
using ExampleHills;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace ExampleHillsSampler;

/// <summary>
/// A small mod of its own that needs both Example Hills and the terrain sampler, so that neither needs the other: whoever has
/// both installs this too.
/// </summary>
public sealed class ExampleHillsSamplerSystem : ModSystem
{
    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI api)
        => api.ModLoader.GetModSystem<TerrainModules>().Register(new ExampleHillsModule());
}

/// <summary>What the sampler asks as a world's generators start: whether Example Hills changes this world, and how.</summary>
public sealed class ExampleHillsModule : TerrainModule
{
    public override string Name => "Example Hills";

    // WorldManager.Seed because that is what the mod's own generator uses. ModuleWorld.Seed is what the game's terrain is
    // made from, which from game 1.23 is another number.
    public override WorldTerrain? Open(ModuleWorld world)
        => world.FindMod("examplehills") is { } mod
            ? new HillsTerrain(new HillShape(world.Api.WorldManager.Seed, world.SeaLevel, world.MapSizeY), mod.Info.Version)
            : null;
}

/// <summary>The hills in one world. They stand on the game's land, so the part is <see cref="IReshapesLand"/>.</summary>
public sealed class HillsTerrain(HillShape shape, string version) : WorldTerrain, IReshapesLand
{
    /// <summary>
    /// All that decides the answers, besides the world's own settings. When it changes, land kept from before is thrown away
    /// and sampled again: so if a new version leaves the hills as they are, a number of its own would be better here than the
    /// mod's version.
    /// </summary>
    public override string Fingerprint => "hills " + version;

    public int Reshape(int worldX, int worldZ, int height) => shape.Raised(worldX, worldZ, height);
}
