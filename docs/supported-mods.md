# Accuracy and supported mods

How right the sampler is, with which terrain mods, and where it is not. How to add a mod is in [modules.md](modules.md).

- [How it is measured](#how-it-is-measured)
- [Figures](#figures)
- [Mods it follows](#mods-it-follows)
- [Mods that need nothing](#mods-that-need-nothing)
- [What it does not follow](#what-it-does-not-follow)

## How it is measured

With the [world check](modules.md#2-against-a-real-world), which anybody can run. It starts the game's dedicated server with a new
world and the mods in question, lets the game generate 25 chunks in each of four places that lie kilometres apart (169 where a row
says "larger area"), and compares every column's height and top rock with what the sampler says of it.

- **Changed by the mod**: the share of the compared columns whose height is not the one the same seed has without the mod. Where it is
  small, the rest of the row says little about the mod.
- **Exact**: the very same block. **Within 1**: at most one block off.
- **Worst place**: the exact share in the worst of the four. A mean hides a river that is missing in one of them.
- **Rock**: the share of columns whose top rock is right.
- A column whose ground a cave has opened is left out. The sampler answers for the land without its caves.
- **1.3.0** is the same world again with the sampler's old version, asked for the same columns.

Every row is one world with default settings, 256 blocks high, on game 1.22.7 unless it says otherwise. Another seed gives
other land, so your figures will be a little different.

## Figures

| World | Changed by the mod | 1.3.0, exact | 2.0, exact | Worst place | Within 1 | Within 3 | Furthest off | Rock |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| None | – | 64.6 % | 100 % | 100 % | 100 % | 100 % | 0 | 99.97 % |
| None, seed 5150 | – | 99.99 % | 99.99 % | 99.99 % | 99.99 % | 100 % | 3 | 99.99 % |
| None, game 1.23.0-pre.5, seed 5150 | – | 11 % | 99.99 % | 99.99 % | 99.99 % | 100 % | 3 | 99.97 % |
| Terra Prety 7.11.2-pre.1 | 100 % | 0 % | 99.99 % | 99.99 % | 99.99 % | 99.99 % | 10 | 99.97 % |
| Terra Prety 7.11.2-pre.1, seed 5150 | 100 % | 0 % | 99.93 % | 99.77 % | 99.99 % | 100 % | 2 | 99.97 % |
| Watersheds 7.0.6 | 46 % | 73.5 % | 99.99 % | 99.99 % | 99.99 % | 99.99 % | 4 | 99.98 % |
| Watersheds 7.0.6, seed 5150 | 46 % | 87 % | 99.98 % | 99.94 % | 99.98 % | 99.98 % | 9 | 99.99 % |
| Watersheds 7.0.6, larger area | 57 % | 59.1 % | 99.26 % | 97.1 % | 99.51 % | 99.68 % | 18 | 99.97 % |
| Rivers 5.0.3, larger area | 6 % | 63.6 % | 99.96 % | 99.9 % | 99.99 % | 99.99 % | 68 | 99.97 % |
| Rivers 5.0.3, game 1.23.0-pre.5 | – | 4.7 % | 99.97 % | 99.89 % | 99.99 % | 99.99 % | 8 | 99.97 % |
| Rivers 5.0.3 with Watersheds 7.0.6, larger area | 56 % | 60.1 % | 98.9 % | 97.1 % | 99.3 % | 99.51 % | 18 | 99.94 % |
| Rivers 5.0.3 with Terra Prety 7.11.2-pre.1, larger area | 98 % | 0 % | 99.97 % | 99.93 % | 99.99 % | 99.99 % | 6 | 99.99 % |
| RiverGen 1.0.2 | 26 % | 46 % | 100 % | 100 % | 100 % | 100 % | 0 | 99.97 % |
| Rivers Extended 0.1.0, larger area | 22 % | 49.2 % | 99.96 % | 99.9 % | 99.99 % | 99.99 % | 6 | 99.97 % |
| River Atlas 1.22.702, larger area | 35 % | 37.2 % | 99.7 % | 99.18 % | 99.85 % | 99.96 % | 20 | 99.98 % |
| River Atlas 1.23.0-pre.502, game 1.23.0-pre.5 | – | – | 99.99 % | 99.99 % | 99.99 % | 99.99 % | 4 | 99.98 % |
| River Atlas 1.22.702 with Terra Prety 7.11.2-pre.1, larger area | 98 % | 0 % | 93.3 % | 85.4 % | 94.6 % | 96.7 % | 19 | 99.91 % |
| River Atlas 1.22.702 with Conquest Landform Overhaul 1.0.4, larger area | 92 % | 42.8 % | 98.7 % | 94.9 % | 99.16 % | 99.67 % | 9 | 99.98 % |
| Alpine Story 0.2.2 | 100 % | 0.2 % | 100 % | 100 % | 100 % | 100 % | 0 | 99.92 % |
| Alpine Story 0.2.2, seed 5150 | 100 % | 0.4 % | 100 % | 100 % | 100 % | 100 % | 0 | 99.94 % |
| Rock Strata Variety 0.0.4 | 0 % | 64.6 % | 100 % | 100 % | 100 % | 100 % | 0 | 99.95 % |
| Wilderlands Geology 1.0.3 | 0 % | 64.6 % | 100 % | 100 % | 100 % | 100 % | 0 | 99.98 % |
| Wilderlands Old World 0.9.1 | – | 67 % | 74 % | 0 % | 74.4 % | 74.5 % | 20 | 99.87 % |
| Conquest Landform Overhaul 1.0.4 | 88 % | 67.9 % | 99.99 % | 99.99 % | 99.99 % | 99.99 % | 8 | 99.98 % |
| Plains and Valleys 1.0.13 | 82 % | 64.8 % | 99.99 % | 99.99 % | 99.99 % | 99.99 % | 18 | 99.96 % |
| Fields and Plateaus 1.0.10 | 79 % | 63.3 % | 99.99 % | 99.98 % | 99.99 % | 99.99 % | 5 | 99.98 % |
| Vistas Beyond 1.0.0 | 83 % | 82.9 % | 99.99 % | 99.99 % | 99.99 % | 99.99 % | 4 | 99.97 % |
| World of Fortune 1.0.1 | 76 % | 65.8 % | 100 % | 100 % | 100 % | 100 % | 0 | 99.98 % |
| Continental World 1.1.2 | 25 % | 77.2 % | 99.99 % | 99.99 % | 100 % | 100 % | 1 | 99.97 % |
| Doden's Landscapes 0.5.4 | 0 % | 64.6 % | 100 % | 100 % | 100 % | 100 % | 0 | 99.97 % |

Measured on 26 December 2026 with 2.0.0-pre.1 and the builds just before it. Some rows need a word:

- **Watersheds in the larger areas**, with Rivers and without. What is far off there is Watersheds' own streams, which the sampler
  leaves out: their beds are up to 18 blocks lower than it says. The rivers of Rivers are right. Within 75 blocks of one, 23,144
  columns were compared, and one of them was more than a block off.
- **Wilderlands Old World** was run 512 blocks high, with the mods it needs. One of its four places is deep sea floor, and there every
  column is 13 to 20 blocks too high. In the other three, 97.6 % to 99.7 % are exact.
- **River Atlas in the larger areas.** What is off there is its rivers and the ponds beside them, which the sampler leaves out. The raised
  land around them is right. The wider the river, the more columns: in the worst of the four places with Terra Prety one of the biggest
  rivers runs through, up to 19 blocks deep.
- **Rivers and River Atlas on 1.23** have no share changed by the mod, and 1.3.0 was not asked beside River Atlas there. That game gives each world a second seed of its own, so there is no same world
  without the mod to compare with.

## Mods it follows

Each has a module in [`AlgernonsTerrainSampler/Supported/`](../AlgernonsTerrainSampler/Supported) or is followed by calling its own
patched generator. A version of a mod that the module does not recognise is named in the log, and the tile service stays off: that is
the sign to tell us.

| Mod | What is followed |
| --- | --- |
| [Terra Prety](https://mods.vintagestory.at/terraprety) | Its landforms and uplift, alone and with [Watersheds](https://mods.vintagestory.at/algernonswatersheds), [Rivers](https://mods.vintagestory.at/rivers) or [RiverGen](https://mods.vintagestory.at/rivergen) |
| [Rivers](https://mods.vintagestory.at/rivers), [RiverGen](https://mods.vintagestory.at/rivergen) | Valleys and river channels, from the mod's own river regions |
| [Rivers Extended](https://mods.vintagestory.at/show/mod/60893) | Its wider valleys, shores and banks. Not how it evens out the land at the edges of map regions, which depends on the order chunks were made in |
| [River Atlas](https://mods.vintagestory.at/riveratlas) | The land it raises inland, and the beds of the lakes it raises with it, alone and with [Terra Prety](https://mods.vintagestory.at/terraprety) or [Conquest Landform Overhaul](https://mods.vintagestory.at/conquestlandformoverhaul). Not its rivers, nor how the climate and the woods change along them. Beside [Rivers](https://mods.vintagestory.at/rivers) or [Watersheds](https://mods.vintagestory.at/algernonswatersheds) it does nothing by itself, and neither does the sampler for it |
| [Watersheds](https://mods.vintagestory.at/algernonswatersheds) | Its heights with erosion, and the rivers of [Rivers](https://mods.vintagestory.at/rivers) when both are there. Not its own streams, which depend on what is already generated |
| [Alpine Story](https://mods.vintagestory.at/show/mod/8657) | Heights, rock and climate, and the woods as they end up: the mod thins them a little with every chunk made |
| [Earth](https://mods.vintagestory.at/earth) | Heights, with rivers, in worlds made as one of its own. The top rock is wrong in places. Finer heights the mod downloads are used once they are there |
| [I Want Realistic Worlds](https://mods.vintagestory.at/iwantrealisticworlds) | Heights, climate and top rock, from its own maps |
| [Rock Strata Variety](https://mods.vintagestory.at/rockstratavariety), [Wilderlands Geology](https://mods.vintagestory.at/show/mod/54047), and any mod that patches `GenRockStrataNew.genBlockColumn` | The top rock |
| [Wilderlands Old World](https://mods.vintagestory.at/show/mod/76229) | The land. Deep sea floors are 13 to 20 blocks too high |
| [Terra Loom](https://mods.vintagestory.at/show/mod/61384), [VS Terrain Diffusion](https://mods.vintagestory.at/vsterraindiffusion) | They put their own heights in the sampler's answers |

## Mods that need nothing

A mod that changes landforms, climate, block layers or rock strata through JSON files is read by the sampler as the game reads it.
A mod that puts things on the land (trees, ruins, ores, caves) does not change the ground, which is all the sampler answers for.

These change the land that way and are in the table above: [Conquest Landform Overhaul](https://mods.vintagestory.at/conquestlandformoverhaul), [Plains and Valleys](https://mods.vintagestory.at/plainsandvalleys), [Fields and Plateaus](https://mods.vintagestory.at/fieldsandplateaus),
[World of Fortune](https://mods.vintagestory.at/show/mod/35113), [Vistas Beyond](https://mods.vintagestory.at/show/mod/49247), [Continental World](https://mods.vintagestory.at/show/mod/21831).

These were run on 23 December 2026 with an earlier build (2.0.0-dev.3) and matched as well as a world without mods did, at their default
settings: [Advanced Geology](https://mods.vintagestory.at/advancedgeology), [Aegis Terrain](https://mods.vintagestory.at/terrain), [All Caves Are Connected](https://mods.vintagestory.at/show/mod/48178), [Biomes](https://mods.vintagestory.at/biomes), [Caves N Caverns](https://mods.vintagestory.at/cavesncaverns), [ClimateScalePatch](https://mods.vintagestory.at/show/mod/59565),
[Conquest Blocklayer Overhaul](https://mods.vintagestory.at/conquestblocklayeroverhaul), [Conquest Geology Overhaul](https://mods.vintagestory.at/conquestgeology), [Conquest VS Edition](https://mods.vintagestory.at/conquest), [Custom Latitude](https://mods.vintagestory.at/customlatitude), [Cylinder World](https://mods.vintagestory.at/cylinderworld),
[Doden's Landscapes](https://mods.vintagestory.at/show/mod/75034), [Floating Landmasses](https://mods.vintagestory.at/floatinglandmasses), [Florasphere](https://mods.vintagestory.at/florasphere), [Geology Additions](https://mods.vintagestory.at/geologyaddons), [I Want Smooth Temperature](https://mods.vintagestory.at/iwantsmoothtemp),
[Interesting Ore Gen](https://mods.vintagestory.at/interestingoregen), [Jurassic WorldGen](https://mods.vintagestory.at/jurassicfauna), [Realistic Biome Generation](https://mods.vintagestory.at/show/mod/47815), [Strelitzia's Geologic Overhaul](https://mods.vintagestory.at/show/mod/24695),
[Temperature Height Tweak](https://mods.vintagestory.at/show/mod/20000), [Terrain Slabs](https://mods.vintagestory.at/terrainslabs), [VanillaPlus WorldGen Patched](https://mods.vintagestory.at/vanillapluspatch), [Vistas Beyond - Smoothed](https://mods.vintagestory.at/show/mod/62816),
[Wilderlands Caves](https://mods.vintagestory.at/show/mod/31780), [Wilderlands Custom Sea Level](https://mods.vintagestory.at/show/mod/46611), [Wilderlands Ground Layers](https://mods.vintagestory.at/show/mod/40133), [Worldgen Fix](https://mods.vintagestory.at/worldgenfix), [Worldgen Fix Remix](https://mods.vintagestory.at/worldgenfixremix). Many of them change
nothing about the height of the ground.

## What it does not follow

| | What you get |
| --- | --- |
| A mod that makes all the land itself and is not known here | Nothing. It is named in the log, and the tile service stays off in that world |
| A mod that patches the game's generator (`GenTerra`), or changes the land after it, and has no module | The land without that mod's change. **The sampler cannot notice this.** `/terrainsampler modules` lists who has patched the generator |
| Two mods that both make the land | Nothing: nobody can tell whose it is |
| Floating islands | A pillar, or no island. A column has one height |
| Caves | The land as if they were not there |
| [Watersheds](https://mods.vintagestory.at/algernonswatersheds)' own streams | The land round them, with erosion. Their beds depend on what has been generated already, and are often some blocks lower than the sampler says, 18 at worst in the figures above |
| The rivers of [River Atlas](https://mods.vintagestory.at/riveratlas) | The land as it is before a river is cut into it: up to 19 blocks too high in the middle of a big one. The mod plans its rivers from a survey of the land around, a minute or more of work for each part of the world. The climate and forest maps along them are the game's own |
| Deep sea floors with [Wilderlands Old World](https://mods.vintagestory.at/show/mod/76229) | A floor 13 to 20 blocks too high |
| The edges of map regions with [Rivers Extended](https://mods.vintagestory.at/show/mod/60893) | A strip where the height can be off by some blocks. The mod evens it out in the order chunks are made. It does not show in the figures above |
| Trees, buildings, and what players have dug or built | The land as it was made |
| Chunks made before a mod was added, removed or updated, or by an older game | The land as the game would make it now |
| [Conquest Landform Overhaul](https://mods.vintagestory.at/conquestlandformoverhaul) with changed settings | With default settings it is right. 1.3.0 kept the landforms of the first world opened since the game was started, and 2.0.0 reads them for every world, which should be what the report was about. Not confirmed: with [ConfigLib](https://mods.vintagestory.at/configlib) 1.13.2 and version 1.0.4 of the mod, a changed setting did not reach the game's own land either. See [issue 2](https://github.com/Algernon733/AlgernonsTerrainSampler/issues/2) |
| [Terra Loom](https://mods.vintagestory.at/show/mod/61384), [VS Terrain Diffusion](https://mods.vintagestory.at/vsterraindiffusion) | By their code they put their own heights into the sampler's answers. Not run here |
