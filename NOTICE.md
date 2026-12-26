# What the MIT licence covers, and what it does not

[LICENSE](LICENSE) covers the work of this project's authors and contributors.

## Vintage Story's own code

Parts of Terrain Sampler Lib are based on the world generation code of Vintage Story's survival mod
([anegostudios/vssurvivalmod](https://github.com/anegostudios/vssurvivalmod)), © Anego Studios, all rights reserved. **Those
parts are not under the MIT licence.** They remain under
[Anego's own terms](https://github.com/anegostudios/vssurvivalmod/blob/master/license.txt), which let you use the code as a
basis for mods of Vintage Story, but not sell it, and ask that at least half of your mod is your own work.

They are mostly in these files, all in `AlgernonsTerrainSampler/`:

- `TerrainSamplerGenTerra.cs`
- `Mapping.cs`
- `Terrain/` (all of it)
- `GenMapsSubstitutions/` (`NoiseLandforms.cs`, `SamplerLandformLayer.cs`, `SamplerGenMaps.cs` and `RockStrataSampler.cs`)

If you copy from those, Anego's terms apply to your copy. The modules, the tile service, the examples and the tools were
written for this project.

## The terrain mods it follows

The modules in `AlgernonsTerrainSampler/Supported/` call the mods they follow, and work some things out the way those mods do.
None of those mods is included here. Each belongs to its own authors, under its own terms.
