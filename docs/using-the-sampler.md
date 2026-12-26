# Using the sampler from your mod

What the land is like at a place nobody has been to yet, for your own mod: its height, its climate, its woods and the rock
under it. This is the guide for mods that *ask*. If your mod *makes* land and you want the sampler to know about it, read
[modules.md](modules.md).

| You want | Use | Where |
| --- | --- | --- |
| One column, or some thousands, now and then | [`SampleColumn`](#single-columns) | Server |
| A map, a horizon, far terrain: whole areas | [Tiles](#whole-areas-tiles) | Server and client |

## Two ways to refer to it

**With a reference** to `AlgernonsTerrainSampler.dll`, and the sampler in your `modinfo.json`. The simplest, when your mod cannot
do without it:

```json
"dependencies": { "game": "1.22.0", "algernonsterrainsampler": "1.3.0" }
```

```xml
<Reference Include="AlgernonsTerrainSampler" HintPath="path/to/AlgernonsTerrainSampler.dll" Private="false" />
```

Name the version you need: `1.3.0` for `SampleColumn`, `2.0.0` for tiles, the top rock and `SampleColumnOrThrow`. While 2.0.0 is
being tested, name the pre-release you have (`2.0.0-pre.1`, say): `2.0.0` is newer than all of them, and the game would refuse.

**Without a reference**, when your mod works without the sampler and is better with it. Ask the game for the mod system by
name, and make a delegate of its method once:

```csharp
private System.Func<int, int, int>? heightAt;

public override void StartServerSide(ICoreServerAPI api)
{
    if (api.ModLoader.GetModSystem("AlgernonsTerrainSampler.TerrainSamplerMod") is { } sampler)
    {
        this.heightAt = sampler.GetType().GetMethod("GetBlockColumnHeight", [typeof(int), typeof(int)])
            ?.CreateDelegate<System.Func<int, int, int>>(sampler);
    }
}
```

Keep the delegate and call that. `MethodInfo.Invoke` for each column is many times slower and makes garbage every time.
(Write `System.Func` in full: the game has a `Func` of its own.)

The mod is called Terrain Sampler Lib since December 2026. Its mod id (`algernonsterrainsampler`), its DLL and its namespaces kept
their old names, so that no mod has to change anything.

## Single columns

On the server. `TerrainSamplerMod.Instance` is the mod system, or `api.ModLoader.GetModSystem<TerrainSamplerMod>()`. Coordinates
are the world's own, as in `Entity.Pos`, not the ones the player sees counted from spawn.

| Method | Gives | When it cannot |
| --- | --- | --- |
| `int GetBlockColumnHeight(int x, int z)` | The height | Sea level |
| `TerrainColumnSample SampleColumn(int x, int z)` | The height, climate and woods | Sea level |
| `TerrainColumnSample SampleColumnWithTopRock(int x, int z)`<br>since 2.0.0 | The same with the top rock, for a little more time | Sea level; no rock |
| `TerrainColumnSample SampleColumnOrThrow(WorldMapCoordinate at)`<br>since 2.0.0 | The same as `SampleColumnWithTopRock` | Throws, and says why |

**If you keep what you are given, use `SampleColumnOrThrow`.** The others always answer, and an answer of sea level
looks like any other. Kept in a cache or drawn on a map, it stays there.

`TerrainColumnSample` holds:

| Property | |
| --- | --- |
| `Height` | The highest solid block of the ground. Not soil that is laid later, not trees, not the water's surface |
| `ClimateColor` | The climate map's raw value: temperature, rainfall and geologic activity, a byte each (`0xTTRRGG`) |
| `Rainfall` | 0 to 1, with the height taken into account |
| `Temperature` | 0 to 1, as the climate map has it, before height and season |
| `ForestDensity`, `ShrubDensity` | 0 to 1. How thick the woods are there, not where each tree stands |
| `TopRock` | The block code of the rock under the soil, such as `game:rock-sandstone`. Empty if not known, and from `SampleColumn` |

**When to ask.** From the run phase `RunGame` on. Before the world's generators have started there is nothing to ask, and the answer
is sea level.

**From which thread.** Any, in a vanilla world and with every mod the sampler supports itself. A module of another mod may
allow only the server's main thread; `/terrainsampler modules` says so, and `SampleColumnOrThrow` throws if you ask from another.

**What it costs.** About 9 microseconds a column when you go through an area row by row (115,000 a second on one thread of a
Ryzen 7 5800X3D). A column far away from the last one costs 1.5 to 4 milliseconds, 8 to 9 with Terra Prety
and Watersheds, and about 85 with [River Atlas](https://mods.vintagestory.at/riveratlas),
because everything around it has to be worked out first. So go through an area in rows. A million columns still take several
seconds, so do that on your own thread, or use tiles.

## Whole areas: tiles

Since 2.0.0. A tile is a square of 129 × 129 samples, one every 1, 2, 4, 8, 16, 32 or 64 blocks. The sampler makes each one once, on
its own threads, keeps it in memory and on disk, and gives it to every mod that asks. It works **on clients too**, over the
sampler's own network channel, so a client mod can know the land round the player on a dedicated server without having a server half
of its own.

```csharp
TerrainTileSystem? tiles = TerrainTileSystem.ClientInstance;      // or ServerInstance
if (tiles?.Available == true)
{
    int step = 4;                                                 // a sample every four blocks: a tile is 512 blocks wide
    long handle = tiles.RequestTile(step,
        TerrainTileSystem.TileIndexOf(step, x), TerrainTileSystem.TileIndexOf(step, z), priority: 0,
        ready: tile => this.Build(tile),                          // on the main thread
        refused: reason => this.Mod.Logger.Notification(reason)); // or this one, never both
}
```

`Available` can be false for a while after joining, or for good: the server may have turned tiles off, or a mod makes its land
that the sampler cannot follow. `UnavailableReason` says which, and `AvailabilityChanged` tells you when it changes. Handle it as you
would a player without the sampler.

[tile-service.md](tile-service.md) has the rest: every field, the limits a server can set, how to do it without a reference, and how
it works inside.

## What to do about wrong land

With a terrain mod the sampler does not know, the heights can be wrong. [supported-mods.md](supported-mods.md) has what is known
to work. On the server, `SampleColumnOrThrow` throws in a world whose land comes from a mod it knows it cannot follow, and tiles are
not available there. A mod that changes the land in a way nobody can notice is the case that remains: if your players report land
that is not there, ask them for `/terrainsampler modules` and `/terrainsampler heightcheck` first.

## Tell us

If your mod uses the sampler, we would like to have it in the list on the
[Mod DB page](https://mods.vintagestory.at/algernonsterrainsampler): leave a comment there, or open an issue.
