# Terrain Sampler Lib

A library mod for Vintage Story that says what the land looks like before it has been generated, with vanilla's world
generation and with the terrain mods below. By Algernon and chrisunfocused. It was called Algernon's Terrain Sampler until
December 2026; its mod id is still `algernonsterrainsampler`, and so is everything other mods find it by.

[On the Mod DB](https://mods.vintagestory.at/algernonsterrainsampler)

| Branch | |
| --- | --- |
| `main` | 1.3.0, the version on the Mod DB |
| `v2` | 2.0.0, being tested. What is marked "since 2.0.0" below is here |

| Guide | For |
| --- | --- |
| [Using the sampler from your mod](docs/using-the-sampler.md) | Mods that want to know the land: far terrain, maps, rivers, roads |
| [Supporting a terrain mod](docs/modules.md) | Mods that make the land |
| [Accuracy and supported mods](docs/supported-mods.md) | Which terrain mods are followed, how exactly, and what is not |
| [The tile service](docs/tile-service.md) | Its design, its settings for servers, its API |
| [Contributing](CONTRIBUTING.md) | Everybody |

## What it gives other mods

- `TerrainSamplerMod.SampleColumn` and `GetBlockColumnHeight`: a column's terrain height, climate, rainfall,
  temperature, forest and shrub density, anywhere in the world, without generating the chunk. Server side.
  They always answer, with sea level where they cannot. If you keep what you are given, or draw it, call
  `SampleColumnOrThrow` (since 2.0.0), which says so instead, a world with a terrain mod it cannot follow included.
  `SampleColumnWithTopRock` (since 2.0.0) adds the column's top rock (`TerrainColumnSample.TopRock`, the block code of
  the rock under its soil, from vanilla's rock strata). [docs/using-the-sampler.md](docs/using-the-sampler.md) is the guide.
- The terrain tile service (since 2.0.0): the same samples as fixed tiles, made once on the server, cached in memory
  and on disk, and sent to clients over the mod's own channel, so a client mod can show terrain far from the player on
  a dedicated server. `TerrainTileSystem.ServerInstance` or `ClientInstance`, then `RequestTile`.
  [docs/tile-service.md](docs/tile-service.md) has the design, the API and the settings.

## Terrain generation mods

A mod that only adds or changes landforms, climate or block layers by assets is followed without anything special. These
change how the land is made, and are followed by asking their own code or by doing as they do (since 2.0.0):
[Terra Prety](https://mods.vintagestory.at/terraprety), [Watersheds](https://mods.vintagestory.at/algernonswatersheds), [Rivers](https://mods.vintagestory.at/rivers), [RiverGen](https://mods.vintagestory.at/rivergen), [Rivers Extended](https://mods.vintagestory.at/show/mod/60893), [River Atlas](https://mods.vintagestory.at/riveratlas), [Alpine Story](https://mods.vintagestory.at/show/mod/8657), [Earth](https://mods.vintagestory.at/earth), [I Want Realistic Worlds](https://mods.vintagestory.at/iwantrealisticworlds), [Wilderlands Old World](https://mods.vintagestory.at/show/mod/76229),
[Rock Strata Variety](https://mods.vintagestory.at/rockstratavariety) and [Wilderlands Geology](https://mods.vintagestory.at/show/mod/54047). [docs/supported-mods.md](docs/supported-mods.md) says what is followed of each, how
exactly, and what is not.

A mod that takes the game's generator out, builds the land in some other way and is not known here is named in the log, and
the tile service is off in its worlds: no terrain is better than terrain that is not there. One that patches the game's
generator, or changes the land after it, cannot be told from a mod that does something harmless there, and the samples are
wrong where it changes the land. `/terrainsampler modules` lists who has patched it.

**Your mod is not here, or you want to support it better yourself?** [docs/modules.md](docs/modules.md) is the guide: what a
module is, how to write one in your own mod or in this repository, and how to test it against a real world.
`examples/ExampleHills` is a whole one.

## For server operators

The tile service is on by default: any player whose client mods ask can have the terrain, climate and top rock of land
round them, out to 32 km, including land nobody has explored. `ModConfig/algernonsterrainsampler.json` turns it off for
clients, requires a privilege, limits how far and how much, and sizes its caches (1 GiB on disk for every world
together) and its bandwidth (docs/tile-service.md, "Settings"). `/terrainsampler tiles` shows its state, and
`/terrainsampler mapcheck` and `rockcheck` compare what the sampler answers with the chunks the world has generated.

## Contributing

[CONTRIBUTING.md](CONTRIBUTING.md) is how. Support for a terrain mod is the most useful thing to add, and its author is the best
person to write it: start with [docs/modules.md](docs/modules.md), and send pull requests to the `v2` branch. You can also keep the
module in your own mod, under your own licence: nothing has to come here.

Most of 2.0.0 was written with AI (Claude), under chrisunfocused's direction.

## Licence

[MIT](LICENSE), except for the parts based on Vintage Story's own code, which stay under Anego Studios' terms.
[NOTICE.md](NOTICE.md) says which those are.

## Building

You'll need to create a file called "Directory.Build.props" to link the project to your Vintage Story folder.

Copypaste this into it and put it in this repository's root folder (git leaves it alone):

```xml
<Project>
  <PropertyGroup>
    <!-- Set this to your Vintage Story installation folder -->
    <GameDirectory>C:\SomeFolder\AnotherFolder\VintageStoryFolderHere</GameDirectory>
  </PropertyGroup>
</Project>
```

The tests (`AlgernonsTerrainSampler.Tests`, xunit) need no running game, only that folder: `dotnet test`.
`pwsh tools/worldcheck/check.ps1` compares the sampler with the land a real server makes, with whatever mods you name
([docs/modules.md](docs/modules.md), "Testing it"). It takes about a minute and needs no window.

| Folder | |
| --- | --- |
| `AlgernonsTerrainSampler/` | The mod. The core knows vanilla's world, and nothing of any other mod |
| `AlgernonsTerrainSampler/Modules/` | The interface other mods' support is written against, and its test kit |
| `AlgernonsTerrainSampler/Supported/` | The mods followed out of the box, a folder each |
| `AlgernonsTerrainSampler/Tiles/` | The tile service ([docs/tile-service.md](docs/tile-service.md)) |
| `examples/` | A terrain mod, its module and its tests, to copy from |
| `tools/worldcheck/` | The check against a real world |
