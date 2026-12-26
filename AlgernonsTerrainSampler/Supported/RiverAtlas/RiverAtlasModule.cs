#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using AlgernonsTerrainSampler.Modules;
using ChunkColumnGenerationDelegate = Vintagestory.API.Common.ChunkColumnGenerationDelegate;
using ModSystem = Vintagestory.API.Common.ModSystem;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Supported.RiverAtlas;

internal sealed class RiverAtlasModule : TerrainModule
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    public override string Name => "River Atlas";

    public override WorldTerrain? Open(ModuleWorld world)
    {
        // Watersheds takes the game's generator out, and River Atlas then gives up: the land is Watersheds' alone.
        if (world.FindSystem("RiverAtlas.RiverMod") is not { } mod || world.FindMod("watersheds") != null)
            return null;

        FieldInfo options = ModuleWorld.Need(mod.GetType().GetField("options", Any), "options");

        // None: a world made before the mod was there, which it leaves alone.
        if (options.GetValue(mod) is not { } settings)
            return null;

        // It raises nothing where the player has turned that off, nor over VS Terrain Diffusion. What is left is its channels.
        PropertyInfo rise = ModuleWorld.Need(settings.GetType().GetProperty("CoastalRise", Any), "CoastalRise");
        if (rise.GetValue(settings) is 0)
            return null;

        const string Land = "RiverAtlas.NativeTerrain";
        Type land = ModuleWorld.Need(mod.GetType().Assembly.GetType(Land), Land);
        ConstructorInfo make = ModuleWorld.Need(land.GetConstructor(Any, [typeof(ICoreServerAPI), settings.GetType(), typeof(bool), land]), $"{Land}()");
        MethodInfo raise = Answers(land, "BankHeight", typeof(int), typeof(int), typeof(int));
        PropertyInfo sea = ModuleWorld.Need(land.GetProperty("Sea", Any), "Sea");
        FieldInfo lakes = ModuleWorld.Need(land.GetField("lakes", Any), "lakes");
        MethodInfo surface = Answers(lakes.FieldType, "CoastalSurface", typeof(int), typeof(int));
        object gate = ModuleWorld.Need(land.GetField("MapGate", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null), "MapGate");
        return new RiverAtlasTerrain(world.Api, mod, options, gate, settings =>
        {
            object one = make.Invoke(BindingFlags.DoNotWrapExceptions, null, [world.Api, settings, true, null], CultureInfo.InvariantCulture);
            return new RaisedLand(
                raise.CreateDelegate<System.Func<int, int, int, int>>(one),
                lakes.GetValue(one) is { } water ? surface.CreateDelegate<System.Func<int, int, int>>(water) : null,
                (int)ModuleWorld.Need(sea.GetValue(one), "Sea"));
        });
    }

    private static MethodInfo Answers(Type type, string name, params Type[] asked)
    {
        MethodInfo method = ModuleWorld.Need(type.GetMethod(name, Any, asked), name);
        return method.ReturnType == typeof(int) ? method : throw new MissingMethodException(type.FullName, name);
    }
}

/// <summary>
/// The land of the River Atlas mod. It patches vanilla's <c>GenTerra</c> to raise the low ground inland, up to a quarter of the
/// world's height, and the lakes there with their beds; then it cuts its rivers.
/// </summary>
/// <remarks>
/// <para>
/// How far a height is raised is asked of the mod's own <c>NativeTerrain</c>. The mod asks another of the same kind for its own
/// estimates of far land. That can work out the height before as well, by running the game's generator for the one column, but the
/// sampler has it already and is ten times as quick at it. The mod still does so for the land around, to know how far to raise: it
/// makes its maps with the game's generators under a lock that the mod also holds over the game's making
/// of a region, so neither gets in the way of the other. The sampler takes it too where it uses the game's generators, as with
/// Terra Prety (<see cref="MapsLock"/>).
/// </para>
/// <para>
/// Where another mod builds the land in the game's place, as Rivers does, River Atlas does not find the generator it patches and
/// gives up as the world starts. The land is the other mod's then, and is left as it is here too.
/// </para>
/// <para>
/// The rivers are left out. The mod plans them from a survey of the land around, a minute or more of work for every part of the
/// world, and one that it has not made yet cannot be told from here.
/// </para>
/// </remarks>
internal sealed class RiverAtlasTerrain(ICoreServerAPI api, ModSystem mod, FieldInfo options, object gate, System.Func<object, RaisedLand> make) : WorldTerrain, IReshapesLand
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    // Each can answer one thread at a time, and keeps the maps and heights it has made: several megabytes.
    private const int MostAtOnce = 4;

    // Null until the generators have started; none where River Atlas raises nothing.
    private RaisedLand[]? lands;

    /// <summary>
    /// Its version and every setting it goes by in this world, those that follow from the version the world was made with among
    /// them, and the story places it raises less around, which it adds as its generator starts.
    /// </summary>
    public override string Fingerprint
    {
        get
        {
            object settings = ModuleWorld.Need(options.GetValue(mod), options.Name);
            return $"riveratlas{(this.lands is { Length: 0 } ? " idle" : "")} {ModuleWorld.VersionOf(api, mod.GetType().Assembly)} {string.Join(' ', settings.GetType().GetProperties(Any)
                .Where(setting => setting.CanWrite).OrderBy(setting => setting.Name, StringComparer.Ordinal).Select(setting => $"{setting.Name}={Say(setting.GetValue(settings))}"))}";
        }
    }

    public override object? MapsLock => gate;

    public override void Settled()
    {
        List<ChunkColumnGenerationDelegate>? terrain = api.Event?.GetRegisteredWorldGenHandlers("standard")?.OnChunkColumnGen[(int)EnumWorldGenPass.Terrain];
        if (terrain?.Any(handler => handler.Target is GenTerra) == false)
        {
            this.lands = [];
            return;
        }

        object settings = ModuleWorld.Need(options.GetValue(mod), options.Name);
        this.lands = [.. Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount / 4, 1, MostAtOnce))
            .Select(_ => make(settings))];
    }

    /// <summary>The raised ground, lake beds included, before the mod cuts its rivers.</summary>
    public int Reshape(int worldX, int worldZ, int height)
    {
        RaisedLand[] all = this.lands ?? throw new InvalidOperationException("River Atlas' generator has not started.");
        if (all.Length == 0)
            return height;

        // The same one for a thread each time, for what it has kept, and another only while that is taken.
        int own = (int)((uint)Environment.CurrentManagedThreadId % (uint)all.Length);
        for (int next = 0; next < all.Length; next++)
        {
            RaisedLand land = all[(own + next) % all.Length];
            if (!Monitor.TryEnter(land))
                continue;

            try
            {
                return land.Raise(worldX, worldZ, height);
            }
            finally
            {
                Monitor.Exit(land);
            }
        }

        lock (all[own])
            return all[own].Raise(worldX, worldZ, height);
    }

    public override void Dispose()
    {
        this.lands = null;
        base.Dispose();
    }

    private static string Say(object? value) => value switch
    {
        null => "",
        string text => text,
        System.Collections.IEnumerable several => $"[{string.Join(',', several.Cast<object>().Select(Say))}]",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };
}

/// <summary>One of the mod's generators, for one thread at a time.</summary>
/// <param name="raise">The height dry ground is raised to, from the one it had.</param>
/// <param name="surface">Where the water of a lake stands, or 0 where it is none of the raised ones; null when the mod raises no lakes.</param>
/// <param name="sea">The sea level.</param>
internal sealed class RaisedLand(System.Func<int, int, int, int> raise, System.Func<int, int, int>? surface, int sea)
{
    // A lake's bed is raised by as much as its water.
    public int Raise(int x, int z, int height)
        => height >= sea ? raise(x, z, height) : height + Math.Max(0, (surface?.Invoke(x, z) ?? 0) - sea);
}
