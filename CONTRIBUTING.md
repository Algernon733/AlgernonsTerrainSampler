# Contributing

You are welcome here, whether you write code or not. The sampler is meant to be shared ground: the mods that make land and the
mods that show it meet in it, so that nobody has to build the same bridge twice.

## Ways to help

| You | What helps most |
| --- | --- |
| play | Try the pre-release with your mods, and tell us where the land shown is not the land you find. [How to report it](#reporting-wrong-land) |
| make a terrain mod | Write its module, or tell us what your mod does to the land. [docs/modules.md](docs/modules.md) is the guide; for many mods it is one call |
| make a mod that uses the sampler | Tell us what you miss. [docs/using-the-sampler.md](docs/using-the-sampler.md) is the guide |
| want to fix something | The [open issues](https://github.com/Algernon733/AlgernonsTerrainSampler/issues) |

## Support for a terrain mod

You know your mod best, so you are the best person to say what its land is like. There are three ways, and only the last one needs
anything from us:

1. **One call in your own mod**, if it makes the land by itself. No reference, no dependency.
2. **A small mod beside yours**, for everything else.
3. **A folder in this repository**, so that your players need nothing extra.

In the first two your code stays yours, under your own licence and with your own way of working. We only see it if you want us to. A
module you register under the name of one of ours takes its place, so you can always do better than we did without asking.

For the third, a pull request with a new module should have:

- the module in a folder of its own under `AlgernonsTerrainSampler/Supported/`, and its line in `SupportedMods.cs`;
- the output of the [world check](docs/modules.md#2-against-a-real-world), good on at least two seeds;
- a line in [docs/supported-mods.md](docs/supported-mods.md), with what it does *not* follow;
- unit tests, if it has arithmetic that can be tested without the game.

If it is not your mod, please ask its author first, and look at its licence. Write the module by asking the mod's own code at run time.
Do not copy its code into this repository unless its licence allows that. Where an author does not want their mod looked into, we don't.

Whoever wrote a module is asked first when its mod changes. We can't promise to test every mod after each of its updates. A module
whose mod has moved on says so in the log and stands aside, and does not show wrong land.

## Changes to the sampler

- Branch from **`v2`** and send the pull request there. `main` is 1.3.0, the version on the Mod DB, until 2.0.0 is out.
- [README](README.md#building) says how to build. `dotnet test` runs the tests in seconds and needs no running game.
- Run the world check with no mods as well: vanilla has to stay exact.
- One thing in a pull request. Say what it does, why, and how you know that it works.
- What other mods may already be calling stays as it is: the mod id, the namespaces, `SampleColumn`, `GetBlockColumnHeight`, and the
  parts of a module that [docs/modules.md](docs/modules.md) calls settled.
- Something bigger? Open an issue first, so that you don't write it for nothing.

## AI

Most of 2.0.0 was written with AI (Claude), under chrisunfocused's direction, and we say so. Your contribution can be written with
AI or without. Two things are asked of both: that you understand it and can answer for it, and that it is tested against a real
world. If AI wrote a good part of it, say so in the pull request.

A module in your own mod is your own affair altogether. If you would rather have nothing to do with AI, that way is there for you: the
interface is all the two sides share.

## Reporting wrong land

[Open an issue](https://github.com/Algernon733/AlgernonsTerrainSampler/issues/new) or leave a comment on the
[Mod DB page](https://mods.vintagestory.at/algernonsterrainsampler), with

- the version of the game and of the sampler;
- your terrain mods with their versions, and any setting of theirs that you changed;
- the world's seed, its height, and the coordinates;
- what `/terrainsampler modules` and `/terrainsampler heightcheck 4` say, standing there (both need operator rights);
- `Logs/server-main.log`, if something in it mentions the sampler. Look through it first: it has player names in it, and on a
  server their addresses too.

A world that was begun with other mods, or an older game, has old land in it that the sampler cannot know of. New land in the same
world is what counts.

## Licence

What goes into this repository is under the [MIT licence](LICENSE), but for the parts that are based on Vintage Story's own code
([NOTICE.md](NOTICE.md)). By sending a pull request you agree to that for what you wrote.
