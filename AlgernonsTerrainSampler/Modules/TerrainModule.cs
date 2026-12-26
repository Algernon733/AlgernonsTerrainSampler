#nullable enable
using System;

namespace AlgernonsTerrainSampler.Modules;

/// <summary>
/// The sampler's support for one mod that shapes the land. The sampler's core knows vanilla's world and nothing of any
/// mod: everything it knows of a mod is in that mod's module, which the mod's author may write and ship.
/// docs/modules.md is the guide, <c>examples/ExampleHills</c> a whole module with its mod and its tests.
/// </summary>
/// <remarks>
/// Register it with <see cref="TerrainModules.Register"/> from a mod system's <c>StartServerSide</c>, or earlier. One
/// object lasts from there until the server stops; what it finds out about a world goes into the
/// <see cref="WorldTerrain"/> it opens.
/// </remarks>
public abstract class TerrainModule
{
    /// <summary>
    /// The mod's name as players know it. A module registered under the name of one that is there already takes its
    /// place, so that a mod can ship better support for itself than the sampler has.
    /// </summary>
    public abstract string Name { get; }

    /// <summary>
    /// Modules are opened, and paint and reshape, in this order, lowest first. It matters only between mods that change the
    /// same thing: give the mod whose world generator comes later the higher number.
    /// </summary>
    public virtual double Order => 0.5;

    /// <summary>
    /// The world is loaded and no world generator has started. Only for a module that has to change something in its mod
    /// before then; whatever it does here, <see cref="Close"/> takes back.
    /// </summary>
    public virtual void BeforeGenerators(ModuleWorld world)
    {
    }

    /// <summary>
    /// What the mod does to this world's land. Asked as the world generators start, once vanilla's map generators are made
    /// (order 0.15, so a mod whose generator starts later has not yet: what needs it belongs in
    /// <see cref="WorldTerrain.Settled"/>), and again each time they are started anew (<c>/wgen regen</c>). Only in worlds of
    /// the type "standard": the sampler answers for no other.
    /// </summary>
    /// <returns>Null when the mod is not there, or does nothing to this world's land.</returns>
    /// <exception cref="Exception">
    /// The mod is there and is not as the module expects it (another version, say). The log then names the mod, and
    /// the tile service stays off: no terrain is better than terrain that is not there. <see cref="ModuleWorld.Need"/> throws a
    /// fitting one.
    /// </exception>
    public abstract WorldTerrain? Open(ModuleWorld world);

    /// <summary>The server stops: takes back what <see cref="BeforeGenerators"/> did.</summary>
    public virtual void Close()
    {
    }
}

/// <summary>
/// One mod's part in one world's land. What part that is, it says by the interfaces it has: <see cref="IBuildsLand"/>,
/// <see cref="IReshapesLand"/>, <see cref="IPaintsMaps"/>, <see cref="INamesRock"/> and, for mods deeper in the game's own
/// generator, <see cref="IChangesGenTerra"/>, <see cref="ICutsRivers"/>, <see cref="IMakesMaps"/> and
/// <see cref="ISamplesColumns"/>.
/// </summary>
/// <remarks>
/// What every answer has to be, whichever interface it belongs to:
/// <list type="bullet">
/// <item>the same for the same column every time, in any order, today and after a restart: tiles are kept on disk for months;</item>
/// <item>worked out from the seed, the world's settings and the mod's own files, never from which chunks exist;</item>
/// <item>without a trace: asking must not change what the world generator makes afterwards;</item>
/// <item>an exception when it cannot be worked out, never a guess.</item>
/// </list>
/// <see cref="ModuleCheck"/> tests what of this can be tested without the game: any order, a fresh start, several threads.
/// </remarks>
public abstract class WorldTerrain : IDisposable
{
    /// <summary>
    /// Everything of the mod that a column's answer depends on and the world's own settings do not show: its version, its
    /// configuration, the data it has downloaded. Tiles made under another fingerprint are not used again. Never empty.
    /// </summary>
    public abstract string Fingerprint { get; }

    /// <summary>
    /// Whether it may be asked from several threads at once. If not, every sample of the world is taken on the server's main
    /// thread, a few milliseconds a tick: some ten tiles a minute in place of hundreds. Read once the game runs.
    /// </summary>
    /// <remarks>
    /// The game generates chunks on a thread of its own all the while, whatever this says. So an answer must never use
    /// anything that changes together with the mod's generator, such as a buffer or a <c>Random</c>, unless both lock it.
    /// </remarks>
    public virtual bool AnyThread => true;

    /// <summary>
    /// Whether the sampler can take this module's word for whose land it is. The sampler looks for mods that build the land in
    /// vanilla's place and refuses a world whose builder it does not know; a module that builds it, or answers for the mod
    /// that does, ends that search. A mod that takes vanilla's generator out and still leaves this world to it says so with
    /// true here and no interface at all.
    /// </summary>
    public virtual bool KnowsTheLand => this is IBuildsLand or ISamplesColumns or ICutsRivers;

    /// <summary>
    /// The lock the mod holds whenever the game's own map generators run, if it has made one: its own use of them and the
    /// game's. The sampler has copies of vanilla's generators and uses the game's only where a mod has put another in their
    /// place; it then takes this lock. Null, as nearly always, when the mod does not use them.
    /// </summary>
    public virtual object? MapsLock => null;

    /// <summary>
    /// Every mod's world generator has started, and the game's chunk threads have not, or are held: the last moment before
    /// columns are asked for, and the only one at which the mod's own generators can be used without a lock. If it throws, the
    /// module counts as one that cannot make sense of its mod.
    /// </summary>
    public virtual void Settled()
    {
    }

    /// <summary>The world closes, or its generators have been started anew and another has taken this one's place.</summary>
    public virtual void Dispose() => GC.SuppressFinalize(this);
}
