# Supporting a terrain mod: modules

The sampler answers for land nobody has generated. It knows how vanilla makes land. If a mod makes it in another way, the
sampler has to be told how, and that is what a **module** is: a small class that answers for one mod.

If your mod does not make land but wants to know about it, [using-the-sampler.md](using-the-sampler.md) is the guide you want.

Anyone can write a module. It can live in your own mod, in a small mod beside it, or in this repository. The seven the sampler
has itself (in the six folders of `AlgernonsTerrainSampler/Supported/`) are written against the same interface you have.

**The shortest way.** If your mod makes the land itself and has a function from a column to its height, it is
[one call](#1-one-call-from-your-own-mod), and then the [world check](#2-against-a-real-world) says whether the heights are right.

Modules need the sampler 2.0.0 or later. Before 2.0.0 is on the Mod DB, build it from this repository's
`v2` branch ([README](../README.md#building)): `dotnet build AlgernonsTerrainSampler -c Release` leaves the mod as a folder,
`AlgernonsTerrainSampler/bin/Release/Mods/algernonsterrainsampler`, which goes into the game's `Mods` folder as it is.

- [Do you need one?](#do-you-need-one)
- [What you need to have first](#what-you-need-to-have-first)
- [Which parts to implement](#which-parts-to-implement)
- [Three ways to ship it](#three-ways-to-ship-it)
- [A module step by step](#a-module-step-by-step)
- [The rules](#the-rules)
- [Testing it](#testing-it)
- [When something is wrong](#when-something-is-wrong)

## Do you need one?

| Your mod | Module? |
| --- | --- |
| Adds or changes landforms, climate, block layers or rock strata through JSON assets or patches | No. The sampler loads the same assets |
| Puts its own `MapLayerBase` into one of `GenMaps`' fields (climate, upheaval, ocean, landforms, forest, shrubs) | No. The sampler sees it there and follows it |
| Changes how the game fills a column with rock (patches `GenRockStrataNew.genBlockColumn`) | No. The sampler calls the patched method |
| Adds things that stand on the land: ruins, trees, ores, caves | No. The sampler answers for the ground without them |
| Patches `GenTerra`, changes the height after it, writes over a region's maps, or makes the land itself | **Yes** |

`/terrainsampler modules` in the game says which mods are followed, and which have patched `GenTerra`.

Not sure? Run the [world check](#2-against-a-real-world) with your mod and without a module. It looks at a hundred chunks in
four places. If your mod is in all of them (its heights differ from the game's everywhere) and it says `RESULT: good`, there
is nothing to do. If your mod changes the land only here and there, such as craters, those chunks may have none of it: go to one
in the game and run `/terrainsampler heightcheck` beside it. (In the game, columns a cave has opened count as wrong, up to one
or two in a hundred, all of them with the sampler too high.)

Without a module, a mod that takes `GenTerra`'s generator out is noticed: the log names it and the tile service stays off, because
no far terrain is better than far terrain that is not there. One that patches `GenTerra`, or changes the land after it, is not
noticed, and the samples are simply wrong where it did.

## What you need to have first

**A function from a column to its height**, that needs nothing but the world's seed, its settings and your own files:

```csharp
int Height(int worldX, int worldZ)
```

If your generator works out its heights inside `OnChunkColumnGeneration`, the real work is to move that into a class of its
own that both your generator and your module call. Do that rather than writing the arithmetic twice: two copies agree
until the first time you change one. `examples/ExampleHills/HillShape.cs` shows the shape of it.

Things that make this hard, and what the existing modules do about them:

| Your generator | What helps |
| --- | --- |
| Reads the block accessor or a neighbouring chunk | It cannot be sampled as it is. Work the value out from the seed in both places |
| Reads the region's maps (`IMapRegion.ClimateMap` and so on) | `ModuleWorld.Map(kind, regionX, regionZ)` gives the same values for any region, generated or not |
| Works a whole chunk or region out at once | Keep the last few in a cache per thread (`ThreadLocal`), as `Supported/Earth` does |
| Draws from a `Random` or an `LCGRandom` in the order chunks come | Seed it from the place (`InitPositionSeed`), or it differs from one world to the next anyway |

## Which parts to implement

A module opens a `WorldTerrain` for the world. What it does there, it says by the interfaces it implements. Most mods need
one or two of the first four. All of it is in the namespace `AlgernonsTerrainSampler.Modules`, and
[`Parts.cs`](../AlgernonsTerrainSampler/Modules/Parts.cs) has every member with what it has to answer.

| Interface | Your mod | Example |
| --- | --- | --- |
| `IBuildsLand`<br>`int Height(int worldX, int worldZ)` | makes the land in place of the game's generator | `Supported/Earth`, `Supported/AlpineStory` |
| `IReshapesLand`<br>`int Reshape(int worldX, int worldZ, int height)` | changes the height the game (or another mod) has made | `examples/ExampleHillsSampler` |
| `IPaintsMaps`<br>`void Paint(RegionMapKind kind, IntDataMap2D map, int regionX, int regionZ)` | writes over a region's climate, upheaval, ocean, landform, forest, shrub or province map | `Supported/RealisticWorlds`, `Supported/Watersheds` |
| `INamesRock`<br>`string? TopRock(int worldX, int worldZ, int height)` | makes its land of a rock the game's strata do not name | `Supported/AlpineStory` |
| `IChangesGenTerra` | patches the arithmetic inside `GenTerra` | `Supported/TerraPrety` |
| `ICutsRivers` | keeps vanilla's land and cuts valleys and channels into it | `Supported/Rivers` |
| `IMakesMaps` | runs its own `GenMaps` in place of the game's | `Supported/Watersheds` |
| `ISamplesColumns` | has a sampler of its own that answers for everything in a column | `Supported/Watersheds` |

`IChangesGenTerra`, `ICutsRivers` and `IMakesMaps` are cut to the mods that have them today, and may still change within 2.x.
The compiler says so (`SAMPLER001`): switch that off with `<NoWarn>$(NoWarn);SAMPLER001</NoWarn>` and tell us that you use
one. The others stay as they are.

A column is put together in this order:

1. The region's maps: from the game's generators or `IMakesMaps`, then painted over by every `IPaintsMaps`.
2. The height: from `ISamplesColumns`; or else `IBuildsLand`; or else vanilla's own, with `IChangesGenTerra` and `ICutsRivers`.
3. `IReshapesLand`, every one, in the modules' order.
4. A dry sea floor is raised, as the game does last of all.
5. The rock at that height: `INamesRock`, or else the game's strata.

An answer of `ISamplesColumns` is taken as complete, so 3 and 4 are left to it, and another mod that reshapes the land beside
it cannot be followed: the log says so, and the tile service stays off. So it is with two mods that both make the land.

"Height" is always the highest solid block of the ground: what `IMapChunk.WorldGenTerrainHeightMap` holds when your generator
is through. Not soil on top, not trees, not the surface of the water. The game's `GenBlockLayers` (order 0.4) may still
raise a **dry sea floor** after that, which is step 4 and not yours to work out: where the ground is below sea level and it
rains little, the game lifts it, by up to 19 blocks. A generator that changes the land after 0.4
cannot be told to the sampler as it is.

## Three ways to ship it

### 1. One call from your own mod

For a mod that makes the land itself: one that can say the height of any column with nothing but the column's place. (If yours
begins from the height the game made, or from a region's maps, it needs [the second way](#2-a-small-mod-beside-yours).) Nothing of
the sampler goes into your mod, no reference and no dependency in `modinfo.json`, and nothing of yours goes into the sampler.
Where the sampler is not installed, or is older than 2.0.0, nothing happens. At the end of `StartServerSide` in a mod system of
yours:

```csharp
public override void StartServerSide(ICoreServerAPI api)
{
    if (api.ModLoader.GetModSystem("AlgernonsTerrainSampler.Modules.TerrainModules") is { } modules)
    {
        ((dynamic)modules).RegisterLand(
            "My Mod",
            (System.Func<ICoreServerAPI, string?>)(_ => "mymod " + this.Mod.Info.Version),   // null: not in this world
            (System.Func<int, int, int>)((x, z) => this.shape.Height(x, z)));                // the highest solid block
    }
}
```

The whole of it, which stays as it is within 2.x:

```csharp
void RegisterLand(string name, System.Func<ICoreServerAPI, string?> fingerprint, System.Func<int, int, int> height,
    System.Func<int, int, int, string?>? topRock = null, bool anyThread = false, bool gameRaisesSeaFloor = true)
```

- **`fingerprint`** is called once, as the world's generators start (order 0.15), and again after `/wgen regen`. It says that
  your mod makes this world's land, and what the heights depend on: your version, and any setting of yours that changes the land
  (see `Fingerprint` [below](#a-module-step-by-step)). A generator of yours that starts later has not started yet, so it must not
  need anything that one sets up. If it throws, the log says so and the world is not sampled.
- **`height`** is asked for once every generator has started, so a shape that is made in your own generator's start is there. From
  then on it is asked for as long as the server runs, and while the game generates chunks on a thread of its own: it must not
  share a buffer or a `Random` with your generator.
- It is called on the server's main thread unless you add `anyThread: true`, which promises that it may be asked from
  several threads at once. That is worth making true: hundreds of tiles a minute in place of some ten. See [the rules](#the-rules).
- `topRock:` takes a `System.Func<int, int, int, string?>` from a column and its height to the code of the rock there
  (`"game:rock-granite"`), or null for what the game's strata say.
- `gameRaisesSeaFloor: false` if your heights are what the world ends up with even under a dry sea. By default the
  sampler raises them there, as the game's `GenBlockLayers` does after your generator.

Write `System.Func`, in full: the game has a `Func` of its own (`Vintagestory.API.Common.Func`), and that one is refused with an
exception, in your `StartServerSide`.

To see that it works, no more is needed than the sampler and your mod in the game's `Mods` folder: `Logs/server-main.log` says
"*My Mod* is followed: it builds the land", and `/terrainsampler heightcheck` compares the chunks round you.

### 2. A small mod beside yours

For everything else in [the table above](#which-parts-to-implement). Its `modinfo.json` depends on both your mod and
`algernonsterrainsampler`, and whoever has both installs it. Neither of the two needs the other. This is what
`examples/ExampleHillsSampler` is.

> **Do not put a class that derives from `TerrainModule` into your main mod**, unless your mod requires the sampler. When
> the sampler is not installed, .NET cannot load that class, the game cannot list your mod's types, and none of your mod
> loads. That is why this is a mod of its own, and why the one call goes through `dynamic`.

The class in your main mod that works out the heights has to be `public`, or the small mod cannot use it.

### 3. In this repository

A folder under `AlgernonsTerrainSampler/Supported/` and one line in `SupportedMods.cs`. Your players then need nothing extra. The
module has to find your mod by reflection, because the sampler does not depend on it. Send it as a pull request to the `v2`
branch, with the [world check](#2-against-a-real-world)'s result. What goes in here is under the [MIT licence](../LICENSE).

A module registered under the name of one of the sampler's own (`"Watersheds"`, say) takes its place. So a mod's author
can always ship better support than the sampler has, without waiting for anybody.

## A module step by step

`examples/` has a mod that raises hills on vanilla's land (`ExampleHills`), its module (`ExampleHillsSampler`) and its tests
(`ExampleHills.Tests`). They are short; reading them first is worth the five minutes. In outline:

```csharp
public sealed class ExampleHillsModule : TerrainModule
{
    public override string Name => "Example Hills";

    // Asked as the world generators start. Null: the mod is not here, or does nothing in this world.
    public override WorldTerrain? Open(ModuleWorld world)
        => world.FindMod("examplehills") is { } mod
            ? new HillsTerrain(new HillShape(world.Api.WorldManager.Seed, world.SeaLevel, world.MapSizeY), mod.Info.Version)
            : null;
}

public sealed class HillsTerrain(HillShape shape, string version) : WorldTerrain, IReshapesLand
{
    public override string Fingerprint => "hills " + version;

    public int Reshape(int worldX, int worldZ, int height) => shape.Raised(worldX, worldZ, height);
}
```

1. **Make a project** for it. The example's own refers to its neighbours in this repository, so outside of it start from this
   one, with the three paths changed, and copy `ExampleHillsModule.cs` and `modinfo.json` beside it:

   ```xml
   <Project Sdk="Microsoft.NET.Sdk">
     <PropertyGroup>
       <TargetFramework>net10.0</TargetFramework>
       <NoWarn>$(NoWarn);CA1416</NoWarn>   <!-- the sampler is built on Windows, and runs on Linux servers all the same -->
       <Nullable>enable</Nullable>
       <GameDirectory>C:/Games/Vintagestory</GameDirectory>
     </PropertyGroup>
     <ItemGroup>
       <Reference Include="VintagestoryAPI" HintPath="$(GameDirectory)/VintagestoryAPI.dll" Private="false" />
       <Reference Include="AlgernonsTerrainSampler" HintPath="C:/path/to/algernonsterrainsampler/AlgernonsTerrainSampler.dll" Private="false" />
       <Reference Include="MyMod" HintPath="C:/path/to/MyMod.dll" Private="false" />
       <None Include="modinfo.json" CopyToOutputDirectory="PreserveNewest" />
     </ItemGroup>
   </Project>
   ```

   And its `modinfo.json`, with your mod's id and version:

   ```json
   {
     "type": "code", "modid": "mymodsampler", "name": "My Mod for the Terrain Sampler", "version": "1.0.0", "authors": [ "You" ],
     "side": "Server",
     "dependencies": { "game": "1.22.0", "mymod": "1.0.0", "algernonsterrainsampler": "2.0.0-pre.1" }
   }
   ```

   Until 2.0.0 is out, name the version you have built, as here: `2.0.0` is newer than any `2.0.0-dev`, so the game would refuse
   the mod.

   `dotnet build -c Release` leaves the DLL and `modinfo.json` in `bin/Release/net10.0`. Those two, in a zip, are the mod.
   A module that uses the landforms needs `Mods/VSEssentials.dll` and `Mods/VSSurvivalMod.dll` of the game too, in the same way.
2. **`Open`** decides whether your mod does anything in this world. When your mod is there but is not as you expect it
   (another version, a renamed field), throw: `ModuleWorld.Need(value, "what it is")` does. The log then names your mod and
   the tile service stays off, in place of wrong land.
3. **Pick the interfaces** from the table above.
4. **`Fingerprint`**: everything your answers depend on that the world's own settings do not show. Tiles are kept on disk for
   months, and a changed fingerprint throws them away. Too little in it and players see old land after an update; too much
   and the server makes every tile again after an update that changed nothing. A number you raise when the land changes is
   best; your version is fine (`ModuleWorld.VersionOf`, or `Mod.Info.Version`). Settings of your own that change the land belong
   in it as well. Never the seed.
5. **Register** it from `StartServerSide`: `api.ModLoader.GetModSystem<TerrainModules>().Register(new ExampleHillsModule())`.

**The seed**: use the one your generator uses. From game 1.23 there are two. `WorldManager.Seed` is known to every player;
the game makes its terrain from another, kept secret, and `ModuleWorld.Seed` is that one.

**When things happen.** `Open` is called as the world generators start, at order 0.15: a mod of yours whose own generator starts
later has not started yet. `WorldTerrain.Settled` comes when all have, just before the game runs; what needs your generator
belongs there. Both come again after `/wgen regen`, with a new `WorldTerrain`. Region maps (`ModuleWorld.Map`) can be asked
for when a column is: not earlier, and not from inside `Paint`.

`ModuleWorld` has what else you may need: the map's size, the landforms, the region maps. Only worlds of the type "standard" are
sampled at all.

What can be overridden besides, and what it is when you do not:

| Member | Of | By default | For |
| --- | --- | --- | --- |
| `Order` | `TerrainModule` | 0.5 | Which of two modules that change the same thing goes first: the lowest |
| `BeforeGenerators`, `Close` | `TerrainModule` | Nothing | A change your module has to make to your mod before any generator starts, and taking it back |
| `Settled` | `WorldTerrain` | Nothing | The moment every generator has started |
| `AnyThread` | `WorldTerrain` | `true` | Whether several threads may ask at once (in the one call it is `false` until you say otherwise) |
| `MapsLock` | `WorldTerrain` | None | A lock your mod holds whenever the game's own map generators run, if it uses them on threads of its own. The sampler then takes it too |
| `KnowsTheLand` | `WorldTerrain` | `true` with `IBuildsLand`, `ICutsRivers` or `ISamplesColumns` | A mod that takes the game's generator out, and whose module has none of the three: `true` says that you know, and that the land is the game's all the same |
| `GameRaisesSeaFloor` | `IBuildsLand` | `true` | Whether the game lifts a dry sea floor over your heights |

## The rules

The [test kit](#testing-it) checks the first, the third and the last, and wonders at a mod that builds the land and gives one
height everywhere. The second and the fourth only show in a real world, and some of the third as well: see below the table.

| Rule | Why |
| --- | --- |
| The same answer for the same column, always: in any order, after a restart, on another machine | A tile made today lies beside one made in March |
| Only from the seed, the settings and your files. Never from which chunks exist | Players would see the land move as they walk |
| From several threads at once. If you cannot, set `AnyThread` to false | On the main thread alone the sampler makes about ten tiles a minute in place of hundreds |
| Asking leaves no trace: no block set, nothing written into a region, no generator's random state moved | Far terrain must not change the world |
| Throw when you cannot answer. Never return 0 or sea level | A thrown answer is tried again or shows as a gap. A wrong one is kept. (A height outside the world is refused as if you had thrown) |
| Quick, and without garbage: under 100 microseconds and 256 bytes a column | A tile is 16,641 columns, and the whole server stops while garbage is collected |

**The game generates chunks on a thread of its own all the while, whatever `AnyThread` says.** So your answers must share
nothing that changes with your generator: no buffer, no `Random`, no "current chunk" field. Give the module an instance of its
own of whatever keeps such things, or lock it in both places. No check can prove this; it shows as land that is wrong once in
a thousand chunks.

For the last: reuse buffers in a `ThreadStatic` or `ThreadLocal`, use `stackalloc` for small ones, keep the last chunk's or
region's results, and avoid LINQ and `MethodInfo.Invoke` for each column (make a delegate once in `Open`).

## Testing it

Three checks, from the quickest to the one that counts.

### 1. Without the game

`ModuleCheck` asks your module for some 3,500 columns in several orders and from four threads at once, and tests every rule
above that can be tested without a world. Give it a way to make a new one rather than the one: the answers have to be the same
after a restart, when nothing is worked out yet. In a unit test:

```csharp
IReadOnlyList<ModuleCheck.Finding> findings = ModuleCheck.Run(
    () => new HillsTerrain(new HillShape(1234, 110, 256), "1.0.0"),
    new ModuleCheck.World());
Assert.All(findings, finding => Assert.True(finding.Result != ModuleCheck.Result.Failed, finding.ToString()));
```

A `Warning` is something you should know, not a fault: that it is slow, or can only be asked on the main thread. On a busy
machine a quick module can be slow once, so do not have a test fail for one.

It asks in the middle of the map, at two places far from there and at the corners. If your mod changes the land only in some
places, name them, or it passes without having seen any: `new ModuleCheck.World { Around = [(512300, 498000)] }`.

`examples/ExampleHills.Tests` runs with `dotnet test` in a second. A test project needs two of the game's DLLs beside it,
`VintagestoryAPI.dll` and `Mods/VSEssentials.dll`: refer to them, and to the sampler's, *without* `Private="false"`.

### 2. Against a real world

This is the one that says whether your module is *right*. It starts the game's dedicated server with your mods in a folder of
its own, has it generate 100 chunks in four places, and compares every column with what the sampler says. No window, no
player, about a minute, and your own worlds are not touched.

It needs Windows, [PowerShell 7](https://learn.microsoft.com/powershell/), the .NET 10 SDK, the game, and a clone of this
repository, which it builds:

```powershell
./tools/worldcheck/check.ps1 -Game C:/Games/Vintagestory -Mods path/to/mymod.zip, path/to/mymod-sampler.zip
```

Run it from inside PowerShell 7: started from another shell as `pwsh check.ps1 -Mods a, b`, the list comes as one word. `-Game`
can be left out once the repository has its [`Directory.Build.props`](../README.md#building). With the
[one call](#1-one-call-from-your-own-mod) there is only your own mod to name. Give it zips, not build folders: two folders of the
same name would become one mod.

```
[worldcheck] Example Hills: reshapes the land
[worldcheck]   Passed: any thread: the same answers to 4 threads at once
[worldcheck] middle: heights: 25 chunks, 25536 columns and 64 opened by caves: 100.00 % exact, 100.00 % within 1 block, 100.00 % within 3; mean error 0.000, bias 0.000, worst 0 at 0, 0
[worldcheck] middle: top rock: 99.97 % right of 25596
[worldcheck] RESULT: good
```

Expect all but a few columns to be exactly right. The sampler answers for the land without its caves, so columns whose ground
a cave has taken away are counted apart. `bias` is the mean of the sampler's height less the world's: above zero, yours is too
high. The result is good when

- 99.5 % of each place's columns are within a block of the world's, and the bias is under half of one,
- 99 % of the top rock is right,
- the region maps the sampler works from are the world's, to the last value (if they are not, begin there),
- no mod was left out and no rule failed.

When it is not good, `columns.csv` in `tools/worldcheck/work/42499` (or the folder of your
`-Port`) has every column with both heights: a map of the error usually says what it is at a glance.

Try a few seeds (`-Seed`) and your mod's other world heights (`-WorldHeight`). `-Radius 6` makes 13 x 13 chunks in each place in
place of 5 x 5, for a mod that changes the land only here and there. `-Keep` runs a new build against the same chunks.

### 3. In your own world

As an operator, in the game:

| Command | |
| --- | --- |
| `/terrainsampler modules` | Which mods are followed here, what each does, and who has patched the game's generator |
| `/terrainsampler heightcheck 4` | The sampler against the chunks round you |
| `/terrainsampler rockcheck 4` | The same for the rock |
| `/terrainsampler mapcheck` | The region maps, value by value |
| `/terrainsampler modulecheck` | The checks of 1, on the modules at work here |

## When something is wrong

The log is `Logs/server-main.log` in the game's data folder, in single player too.

| You see | Look at |
| --- | --- |
| The log does not say "*Your Mod* is followed" | `Open` returned null, or `Register` was not called. `/terrainsampler modules` shows it |
| "this version of *Your Mod* is not one the sampler knows" | `Open` threw; the reason is in the same line |
| "came too late" | `Register` or `RegisterLand` was called after the world had loaded. Call it from `StartServerSide` |
| In the log: "This world's terrain is not one the sampler knows: *Your Mod* builds the land in place of the game." In the world check: "there is no module for it" | Your mod is there and the sampler has not been told of it: the module was not registered, or its `Open` returned null. Or your mod takes the game's generator out and your module has neither `IBuildsLand` nor `KnowsTheLand` |
| "they cannot both be followed" | Your module and another each want the last word on the land. When yours only changes what the other made, use `IReshapesLand`; beside an `ISamplesColumns` not even that is possible |
| "no longer asked" or "not kept any more" | An `ISamplesColumns` threw while the server ran, or a `/wgen regen` changed the land. Tiles are not made until the server starts again, so that none is made of both. Any other module that throws loses that one tile, and it is tried again |
| "*Your Mod* and *Another* all build this world's land" | Two modules want the same part. The first in `Order` is asked, and the tile service stays off, because nobody can tell whose land it is. If yours only changes what the other made, use `IReshapesLand` |
| "answered the height 5000 at ..." | A height outside the world. No tile is made of it |
| "could not be sampled and was given as sea level" | A module threw. Said once, with what it threw; the tile service leaves such a tile out |
| A bias of a few blocks everywhere | Your height is probably the first air block, or has the soil on it. The highest solid block is wanted |
| Right on land, wrong under the sea | The dry sea floor. `IBuildsLand.GameRaisesSeaFloor` says whether the game goes over your heights afterwards |
| Right in the middle of a region, wrong at its edges | The maps' padding: `TopLeftPadding` values lie outside the region on each side |
| `any thread` fails, `any order` passes | A buffer or cache shared between threads |
| Right in a new world, wrong after `/wgen regen` | Something kept from the last `Open`. Keep it in the `WorldTerrain`, not in the module |
