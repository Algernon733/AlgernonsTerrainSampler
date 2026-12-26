#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Vintagestory.API.Datastructures;

namespace AlgernonsTerrainSampler.Modules;

/// <summary>
/// The modules at work in the world, sorted by the parts they have in it. Made whole and not changed but by
/// <see cref="GiveUp"/>, so any thread can read it: when the world's generators are started anew there is another.
/// </summary>
internal sealed class RunningModules
{
    public static readonly RunningModules None = new([], [], null);

    [ThreadStatic]
    private static int painting;

    private volatile string[] unknown;

    /// <param name="opened">The modules with something to do in this world, in their order.</param>
    /// <param name="unknown">The names of the mods whose module could not make sense of them.</param>
    /// <param name="warn">Told of modules that want the same thing, and of one that has to be left out.</param>
    public RunningModules(IReadOnlyList<(string Name, WorldTerrain Terrain)> opened, IReadOnlyList<string> unknown, Action<string>? warn)
    {
        this.All = opened;
        this.Land = Only<IBuildsLand>("build this world's land");
        this.Rivers = Only<ICutsRivers>("cut this world's rivers");
        this.GenTerra = Only<IChangesGenTerra>("change the game's generator");
        this.Columns = Only<ISamplesColumns>("answer for whole columns");
        this.Maps = Only<IMakesMaps>("make this world's maps");
        this.Reshapers = [.. opened.Select(module => module.Terrain).OfType<IReshapesLand>()];
        this.Painters = [.. opened.Select(module => module.Terrain).OfType<IPaintsMaps>()];
        this.Rocks = [.. opened.Select(module => module.Terrain).OfType<INamesRock>()];
        this.MapsLock = opened.Select(module => module.Terrain.MapsLock).FirstOrDefault(gate => gate != null);
        this.unknown = [.. unknown, .. LeftOut()];

        // The modules whose part another's answer leaves no room for.
        IEnumerable<string> LeftOut()
        {
            WorldTerrain? builder = (this.Columns ?? this.Land ?? (object?)this.Rivers) as WorldTerrain;
            foreach ((string name, WorldTerrain terrain) in opened)
            {
                // Whoever is asked for a part it has too, or answers without it.
                object?[] rivals =
                [
                    terrain is IBuildsLand or ISamplesColumns or ICutsRivers && !GoTogether(builder!, terrain) ? builder : null,
                    terrain is IReshapesLand ? this.Columns : null,
                    terrain is IChangesGenTerra ? this.GenTerra : null,
                    terrain is IMakesMaps ? this.Maps : null,
                ];
                if (rivals.FirstOrDefault(rival => rival != null && !ReferenceEquals(rival, terrain)) is not WorldTerrain before)
                    continue;

                warn?.Invoke($"{name} {PartsOf(terrain)}, and {this.NameOf(before)} {PartsOf(before)}: they cannot both be followed, so the sampler cannot tell this world's land.");
                yield return name;
            }
        }

        // The sampler's own that are known to: Watersheds cuts the rivers of Rivers itself, and Rivers has taken RiverGen's place.
        static bool GoTogether(WorldTerrain builder, WorldTerrain other)
            => IsOurs(builder) && IsOurs(other) && other is ICutsRivers && builder is ISamplesColumns or ICutsRivers;

        static bool IsOurs(WorldTerrain terrain) => terrain.GetType().Namespace?.StartsWith("AlgernonsTerrainSampler.Supported", StringComparison.Ordinal) == true;

        T? Only<T>(string what)
            where T : class
        {
            (string Name, WorldTerrain Terrain)[] can = [.. opened.Where(module => module.Terrain is T)];
            if (can.Length > 1)
                warn?.Invoke($"{string.Join(" and ", can.Select(module => module.Name))} all {what}. The first of them, {can[0].Name}, is the one asked.");
            return can.Length == 0 ? null : can[0].Terrain as T;
        }
    }

    public IReadOnlyList<(string Name, WorldTerrain Terrain)> All { get; }

    /// <summary>The names of the mods whose part in the land cannot be told: the tile service stays off.</summary>
    public IReadOnlyList<string> Unknown => this.unknown;

    /// <summary>Whether this thread is in a module's <see cref="IPaintsMaps.Paint"/>.</summary>
    public static bool IsPainting => painting > 0;

    public IBuildsLand? Land { get; }

    public ICutsRivers? Rivers { get; }

    public IChangesGenTerra? GenTerra { get; }

    public ISamplesColumns? Columns { get; }

    public IMakesMaps? Maps { get; }

    public IReshapesLand[] Reshapers { get; }

    public IPaintsMaps[] Painters { get; }

    public INamesRock[] Rocks { get; }

    /// <summary>What to hold while one of the game's own map generators runs, where a mod says (<see cref="WorldTerrain.MapsLock"/>).</summary>
    public object? MapsLock { get; }

    /// <summary>
    /// Whether the land is built from landforms no place has been forced in (<see cref="IChangesGenTerra.BuildsBeforeForcedPlaces"/>).
    /// Not where a rivers mod has put its own generator in <c>GenTerra</c>'s place: that keeps landforms of its own, read from
    /// the region's map when it is done.
    /// </summary>
    public bool BuildsBeforeForcedPlaces => this.Rivers == null && this.GenTerra?.BuildsBeforeForcedPlaces == true;

    /// <summary>Whether a module answers for whoever builds the land in the game's place.</summary>
    public bool KnowTheLand => this.All.Any(module => module.Terrain.KnowsTheLand && module.Terrain is not ILeavesTheLand);

    /// <summary>The names of the modules that may only be asked on the main thread.</summary>
    public IReadOnlyList<string> MainThreadOnly => [.. this.All.Where(module => !module.Terrain.AnyThread).Select(module => module.Name)];

    /// <summary>The name of the module this is a part of.</summary>
    public string NameOf(object part) => this.All.FirstOrDefault(module => ReferenceEquals(module.Terrain, part)).Name ?? "a module";

    /// <summary>Each module and all its answers depend on, for the tile cache's identity.</summary>
    public string Fingerprint
        => string.Concat(this.All.Select(module => string.Create(CultureInfo.InvariantCulture, $"{module.Name.Length}:{module.Name}={module.Terrain.Fingerprint.Length}:{module.Terrain.Fingerprint};")));

    /// <summary>Counts a module as unknown that has failed since it was opened.</summary>
    public void GiveUp(string name) => this.unknown = [.. this.unknown, name];

    /// <summary>Has every module that paints do so, in order.</summary>
    public void Paint(RegionMapKind kind, IntDataMap2D map, int regionX, int regionZ)
    {
        if (this.Painters.Length == 0)
            return;

        painting++;
        try
        {
            foreach (IPaintsMaps painter in this.Painters)
                painter.Paint(kind, map, regionX, regionZ);
        }
        finally
        {
            painting--;
        }
    }

    /// <summary>What a module does here, in words, for the log and the <c>modules</c> command.</summary>
    public static string PartsOf(WorldTerrain terrain)
    {
        List<string> parts = [];
        void Say<T>(string what)
        {
            if (terrain is T)
                parts.Add(what);
        }

        Say<ISamplesColumns>("answers for whole columns");
        Say<IBuildsLand>("builds the land");
        Say<ICutsRivers>("cuts rivers");
        Say<IChangesGenTerra>("changes the game's generator");
        Say<IReshapesLand>("reshapes the land");
        Say<IMakesMaps>("makes the region maps");
        Say<IPaintsMaps>("paints the region maps");
        Say<INamesRock>("names the rock");
        return parts.Count == 0 ? "leaves this world's land to the game" : string.Join(", ", parts);
    }
}
