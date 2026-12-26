#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using Vintagestory.API.Datastructures;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Modules;

/// <summary>
/// Tests a module's answers against the rules every module keeps (<see cref="WorldTerrain"/>), without a running game: for
/// the unit tests of whoever writes one, and behind <c>/terrainsampler modulecheck</c>. Whether the answers are the world's
/// land is another question, which only generated chunks can answer (<see cref="WorldCheck"/>).
/// </summary>
/// <example>
/// <code>
/// IReadOnlyList&lt;ModuleCheck.Finding&gt; findings = ModuleCheck.Run(() => new HillsTerrain(seed: 1), new ModuleCheck.World());
/// Assert.DoesNotContain(findings, finding => finding.Result == ModuleCheck.Result.Failed);
/// </code>
/// </example>
public static class ModuleCheck
{
    private const int Threads = 4;

    /// <summary>Above these a finding is a warning: a tile is 16,641 columns, and players wait for hundreds of them.</summary>
    private const double SlowMicroseconds = 100;
    private const double MuchGarbage = 256;

    public enum Result
    {
        Passed,
        Warning,
        Failed,
    }

    /// <summary>What one check came to.</summary>
    public sealed record Finding(Result Result, string Check, string Detail)
    {
        public override string ToString() => $"{this.Result}: {this.Check}: {this.Detail}";
    }

    /// <summary>The world the module is asked about: the size of an ordinary one unless told otherwise.</summary>
    public sealed record World
    {
        public int MapSizeX { get; init; } = 1024000;

        public int MapSizeY { get; init; } = 256;

        public int MapSizeZ { get; init; } = 1024000;

        public int RegionSize { get; init; } = 512;

        /// <summary>The columns round which it is asked; by default the middle of the map, two far places and its corners.</summary>
        public IReadOnlyList<(int X, int Z)>? Around { get; init; }
    }

    /// <summary>
    /// Every check that fits the parts the module has. <paramref name="make"/> gives a new one each time it is asked, as the
    /// module's <c>Open</c> does after a restart: the answers must not depend on what an earlier one had worked out.
    /// </summary>
    public static IReadOnlyList<Finding> Run(System.Func<WorldTerrain> make, World world)
    {
        ArgumentNullException.ThrowIfNull(make);
        using WorldTerrain first = make();
        return Run(first, make, world);
    }

    /// <summary>
    /// The checks on one that is there already, such as a running world's. What it has kept from one check helps it through the
    /// next, so a test should use the other way.
    /// </summary>
    public static IReadOnlyList<Finding> Run(WorldTerrain terrain, World world) => Run(terrain, null, world);

    private static IReadOnlyList<Finding> Run(WorldTerrain terrain, System.Func<WorldTerrain>? make, World world)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(world);
        List<Finding> findings = [];
        CheckFingerprint(terrain, make, findings);
        if (Asks(terrain))
            CheckColumns(terrain, make, world, findings);
        if (terrain is IPaintsMaps)
            CheckPainting(terrain, make, world, findings);
        if (findings.Count == 1 && !terrain.KnowsTheLand && terrain is not (IChangesGenTerra or IMakesMaps))
            findings.Add(new(Result.Failed, "parts", "it has none of the parts a mod can have in a world's land, and does not say that the land is the game's"));
        return findings;
    }

    private static bool Asks(WorldTerrain terrain) => terrain is IBuildsLand or IReshapesLand or INamesRock or ICutsRivers or ISamplesColumns;

    // Does something with a new one, or with the one there is when no more can be made.
    private static T WithAnother<T>(WorldTerrain terrain, System.Func<WorldTerrain>? make, System.Func<WorldTerrain, T> use)
    {
        if (make == null)
            return use(terrain);

        using WorldTerrain another = make();
        return use(another);
    }

    private static void CheckFingerprint(WorldTerrain terrain, System.Func<WorldTerrain>? make, List<Finding> findings)
    {
        string first = terrain.Fingerprint, second = WithAnother(terrain, make, another => another.Fingerprint);
        findings.Add(string.IsNullOrWhiteSpace(first) ? new(Result.Failed, "fingerprint", "it is empty")
            : first != second ? new(Result.Failed, "fingerprint", $"it changed from one look to the next, from \"{first}\" to \"{second}\"")
            : new(Result.Passed, "fingerprint", first.Length > 80 ? first[..80] + "..." : first));
    }

    // All that a module says of one column. Deep and High: what it makes of a sea floor and of a mountain there.
    private readonly record struct Answer(int Height, int Deep, int Reshaped, int High, string? Rock, RiverColumn River, int Shore, TerrainColumnSample? Whole)
    {
        public int Lowest => Math.Min(Math.Min(this.Height, this.Shore), Math.Min(this.Deep, Math.Min(this.Reshaped, this.High)));

        public int Highest => Math.Max(Math.Max(this.Height, this.Shore), Math.Max(this.Deep, Math.Max(this.Reshaped, this.High)));
    }

    // The game's sea level in a world of this height (GenTerra.AssetsFinalize).
    private static int SeaLevel(World world) => (int)(0.4313725490196078 * world.MapSizeY);

    private static Answer Ask(WorldTerrain terrain, World world, int x, int z)
    {
        int plain = SeaLevel(world) + 20;
        TerrainColumnSample? whole = (terrain as ISamplesColumns)?.Sample(x, z);
        int height = (terrain as IBuildsLand)?.Height(x, z) ?? (terrain as ISamplesColumns)?.Height(x, z) ?? plain;
        int deep = height, reshaped = height, high = height;
        if (terrain is IReshapesLand reshaper)
        {
            deep = reshaper.Reshape(x, z, SeaLevel(world) - 30);
            reshaped = reshaper.Reshape(x, z, height);
            high = reshaper.Reshape(x, z, world.MapSizeY * 4 / 5);
        }

        string? rock = (terrain as INamesRock)?.TopRock(x, z, reshaped);
        if (terrain is not ICutsRivers rivers)
            return new(height, deep, reshaped, high, rock, default, reshaped, whole);

        RiverColumn river = rivers.ForChunk(x / Mapping.CHUNK_SIZE, z / Mapping.CHUNK_SIZE).At(x, z);
        return new(height, deep, reshaped, high, rock, river, rivers.Shore(river, x, z, height), whole);
    }

    /// <summary>What went wrong, without the wrapping of a call by reflection.</summary>
    private static string Cause(Exception ex)
    {
        while (ex is System.Reflection.TargetInvocationException or TypeInitializationException && ex.InnerException != null)
            ex = ex.InnerException;
        string at = ex.StackTrace?.Split('\n')[0].Trim() ?? "";
        return $"{ex.GetType().Name}: {ex.Message} {at}";
    }

    private static void CheckColumns(WorldTerrain terrain, System.Func<WorldTerrain>? make, World world, List<Finding> findings)
    {
        (int X, int Z)[] columns = [.. Columns(world)];
        Answer[] answers = new Answer[columns.Length];
        int at = 0;
        try
        {
            for (; at < columns.Length; at++)
                answers[at] = Ask(terrain, world, columns[at].X, columns[at].Z);
        }
        catch (Exception ex)
        {
            findings.Add(new(Result.Failed, "every column", $"it threw at {Place(columns[at])}: {Cause(ex)}"));
            return;
        }

        findings.Add(new(Result.Passed, "every column", string.Create(CultureInfo.InvariantCulture, $"answers for all {columns.Length} asked, the corners of the map among them")));

        int most = world.MapSizeY - 2;
        int bad = Array.FindIndex(answers, answer => answer.Lowest < 1 || answer.Highest > most);
        findings.Add(bad >= 0
            ? new(Result.Failed, "heights", string.Create(CultureInfo.InvariantCulture, $"{(answers[bad].Lowest < 1 ? answers[bad].Lowest : answers[bad].Highest)} at {Place(columns[bad])} is not between 1 and {most}"))
            : new(Result.Passed, "heights", string.Create(CultureInfo.InvariantCulture, $"from {answers.Min(a => a.Lowest)} to {answers.Max(a => a.Highest)}{(terrain is IReshapesLand ? ", made of a sea floor, a plain and a mountain in each place" : "")}")));

        // Sea level in place of an exception is the guess the rules forbid, and nothing else here would show it.
        if (terrain is IBuildsLand or ISamplesColumns && Array.TrueForAll(answers, answer => answer.Height == answers[0].Height))
            findings.Add(new(Result.Warning, "one height for all", string.Create(CultureInfo.InvariantCulture, $"every column asked, far apart as they are, is {answers[0].Height} high: right only for a world that flat")));

        if (terrain is ISamplesColumns)
        {
            int two = Array.FindIndex(answers, answer => answer.Whole is { } whole && whole.Height != answer.Height);
            findings.Add(two >= 0
                ? new(Result.Failed, "one height", string.Create(CultureInfo.InvariantCulture, $"Sample says {answers[two].Whole!.Value.Height} at {Place(columns[two])}, and Height says {answers[two].Height}"))
                : new(Result.Passed, "one height", "Sample and Height agree"));
        }

        // Another order, from one that has worked nothing out yet, so that anything carried from one column to the next shows.
        int[] order = [.. Enumerable.Range(0, columns.Length)];
        new Random(1).Shuffle(order);
        int differs = WithAnother(terrain, make, another => Array.FindIndex(order, i => !Ask(another, world, columns[i].X, columns[i].Z).Equals(answers[i])));
        findings.Add(differs >= 0
            ? new(Result.Failed, "any order", $"{Place(columns[order[differs]])} gave another answer when {(make == null ? "" : "a new one was asked for ")}the columns {(make == null ? "were asked " : "")}in another order")
            : new(Result.Passed, "any order", $"the same answers {(make == null ? "" : "from a new one ")}in another order"));

        if (terrain.AnyThread)
            findings.Add(WithAnother(terrain, make, another => CheckThreads(another, world, columns, answers)));
        else
            findings.Add(new(Result.Warning, "any thread", "it may only be asked on the server's main thread, so far terrain comes in slowly: some ten tiles a minute"));

        CheckCost(terrain, world, columns, findings);
    }

    private static Finding CheckThreads(WorldTerrain terrain, World world, (int X, int Z)[] columns, Answer[] answers)
    {
        string? wrong = null;
        using Barrier together = new(Threads);
        Thread[] threads = [.. Enumerable.Range(0, Threads).Select(n => new Thread(() =>
        {
            int[] order = [.. Enumerable.Range(0, columns.Length)];
            new Random(n + 2).Shuffle(order);
            together.SignalAndWait();
            foreach (int i in order)
            {
                if (Volatile.Read(ref wrong) != null)
                    return;

                try
                {
                    if (!Ask(terrain, world, columns[i].X, columns[i].Z).Equals(answers[i]))
                        _ = Interlocked.CompareExchange(ref wrong, $"{Place(columns[i])} gave another answer while {Threads} threads asked at once", null);
                }
                catch (Exception ex)
                {
                    _ = Interlocked.CompareExchange(ref wrong, $"it threw at {Place(columns[i])} while {Threads} threads asked at once: {Cause(ex)}", null);
                }
            }
        }))];
        foreach (Thread thread in threads)
            thread.Start();
        foreach (Thread thread in threads)
            thread.Join();
        return wrong != null ? new(Result.Failed, "any thread", wrong) : new(Result.Passed, "any thread", $"the same answers to {Threads} threads at once");
    }

    // As a tile asks: row by row, each thing once, a chunk's rivers once a chunk; and once everything it keeps is made.
    private static void CheckCost(WorldTerrain terrain, World world, (int X, int Z)[] columns, List<Finding> findings)
    {
        ISamplesColumns? whole = terrain as ISamplesColumns;
        IBuildsLand? land = terrain as IBuildsLand;
        IReshapesLand? reshaper = terrain as IReshapesLand;
        INamesRock? rock = terrain as INamesRock;
        ICutsRivers? rivers = terrain as ICutsRivers;
        IRiversOfChunk? near = null;
        (int X, int Z) chunk = (-1, -1);
        int plain = SeaLevel(world) + 20;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Stopwatch timer = Stopwatch.StartNew();
        foreach ((int x, int z) in columns)
        {
            int height = whole?.Sample(x, z)?.Height ?? whole?.Height(x, z) ?? land?.Height(x, z) ?? plain;
            if (rivers != null)
            {
                if (chunk != (x / Mapping.CHUNK_SIZE, z / Mapping.CHUNK_SIZE))
                {
                    chunk = (x / Mapping.CHUNK_SIZE, z / Mapping.CHUNK_SIZE);
                    near = rivers.ForChunk(chunk.X, chunk.Z);
                }

                height = rivers.Shore(near!.At(x, z), x, z, height);
            }

            height = reshaper?.Reshape(x, z, height) ?? height;
            _ = rock?.TopRock(x, z, height);
        }

        double microseconds = timer.Elapsed.TotalMicroseconds / columns.Length;
        double garbage = (double)(GC.GetAllocatedBytesForCurrentThread() - bytes) / columns.Length;
        findings.Add(new(
            microseconds > SlowMicroseconds ? Result.Warning : Result.Passed,
            "speed",
            string.Create(CultureInfo.InvariantCulture, $"{microseconds:F1} microseconds a column, {microseconds * 16641 / 1e6:F2} s a tile{(microseconds > SlowMicroseconds ? $"; under {SlowMicroseconds:F0} is good" : "")}")));
        findings.Add(new(
            garbage > MuchGarbage ? Result.Warning : Result.Passed,
            "garbage",
            string.Create(CultureInfo.InvariantCulture, $"{garbage:F0} bytes a column{(garbage > MuchGarbage ? $"; under {MuchGarbage:F0} is good, because the whole server stops while it is cleared up" : "")}")));
    }

    private static void CheckPainting(WorldTerrain terrain, System.Func<WorldTerrain>? make, World world, List<Finding> findings)
    {
        IPaintsMaps painter = (IPaintsMaps)terrain;
        List<(RegionMapKind Kind, int X, int Z, int[] Data)> painted = [];
        (int X, int Z) middle = (world.MapSizeX / 2 / world.RegionSize, world.MapSizeZ / 2 / world.RegionSize);
        foreach (RegionMapKind kind in Enum.GetValues<RegionMapKind>())
        {
            foreach ((int x, int z) in ((int, int)[])[middle, (middle.X + 5, middle.Z - 3), (0, 0)])
            {
                IntDataMap2D first = Blank(kind, world.RegionSize), second = Blank(kind, world.RegionSize);
                int size = first.Size;
                int[] data = first.Data;
                try
                {
                    painter.Paint(kind, first, x, z);
                    painter.Paint(kind, second, x, z);
                }
                catch (Exception ex)
                {
                    findings.Add(new(Result.Failed, "painting", $"it threw at the {Name(kind)} map of region {x}, {z}: {Cause(ex)}"));
                    return;
                }

                if (first.Size != size || !ReferenceEquals(first.Data, data))
                {
                    findings.Add(new(Result.Failed, "painting", $"it gave the {Name(kind)} map of region {x}, {z} other {(first.Size != size ? "sizes" : "data")}, in place of changing the values in it"));
                    return;
                }

                if (!first.Data.AsSpan().SequenceEqual(second.Data))
                {
                    findings.Add(new(Result.Failed, "painting", $"the {Name(kind)} map of region {x}, {z} came out differently the second time"));
                    return;
                }

                painted.Add((kind, x, z, data));
            }
        }

        string? wrong = WithAnother(terrain, make, another => PaintTogether((IPaintsMaps)another, painted, terrain.AnyThread ? Threads : 1, world));
        findings.Add(wrong != null
            ? new(Result.Failed, "painting", wrong)
            : new(Result.Passed, "painting", $"every map the same twice{(terrain.AnyThread ? $", and by {Threads} threads at once" : "")}"));
    }

    // Every map again, on several threads at once, each in an order of its own.
    private static string? PaintTogether(IPaintsMaps painter, List<(RegionMapKind Kind, int X, int Z, int[] Data)> painted, int threads, World world)
    {
        string? wrong = null;
        void Paint(int n)
        {
            (RegionMapKind Kind, int X, int Z, int[] Data)[] order = [.. painted];
            new Random(n + 2).Shuffle(order);
            foreach ((RegionMapKind kind, int x, int z, int[] data) in order)
            {
                try
                {
                    IntDataMap2D map = Blank(kind, world.RegionSize);
                    painter.Paint(kind, map, x, z);
                    if (!map.Data.AsSpan().SequenceEqual(data))
                        _ = Interlocked.CompareExchange(ref wrong, $"the {Name(kind)} map of region {x}, {z} came out differently in another order{(threads > 1 ? $", {threads} threads painting at once" : "")}", null);
                }
                catch (Exception ex)
                {
                    _ = Interlocked.CompareExchange(ref wrong, $"it threw at the {Name(kind)} map of region {x}, {z}{(threads > 1 ? $" while {threads} threads painted at once" : "")}: {Cause(ex)}", null);
                }
            }
        }

        if (threads == 1)
        {
            Paint(0);   // on the caller's thread: it may be the only one it allows
            return wrong;
        }

        Thread[] all = [.. Enumerable.Range(0, threads).Select(n => new Thread(() => Paint(n)))];
        foreach (Thread thread in all)
            thread.Start();
        foreach (Thread thread in all)
            thread.Join();
        return wrong;
    }

    // A map of the size and padding the region has, with nothing but zeros in it.
    private static IntDataMap2D Blank(RegionMapKind kind, int regionSize)
    {
        (int scale, int padding) = kind switch
        {
            RegionMapKind.Climate => (TerraGenConfig.climateMapScale, 2),
            RegionMapKind.Upheaval => (TerraGenConfig.climateMapScale, 3),
            RegionMapKind.Ocean => (TerraGenConfig.oceanMapScale, 5),
            RegionMapKind.Landform => (TerraGenConfig.landformMapScale, TerraGenConfig.landformMapPadding),
            RegionMapKind.Provinces => (TerraGenConfig.geoProvMapScale, TerraGenConfig.geoProvMapPadding),
            RegionMapKind.Forest => (TerraGenConfig.forestMapScale, 0),
            _ => (TerraGenConfig.shrubMapScale, 0),
        };
        bool density = kind is RegionMapKind.Forest or RegionMapKind.Shrubs;
        int size = (regionSize / scale) + (density ? 1 : 2 * padding);
        return new IntDataMap2D { Data = new int[size * size], Size = size, TopLeftPadding = padding, BottomRightPadding = density ? 1 : padding };
    }

    // Squares of columns, close together and a few blocks apart, and the corners of the map.
    private static IEnumerable<(int X, int Z)> Columns(World world)
    {
        const int Side = 24;
        int middleX = world.MapSizeX / 2, middleZ = world.MapSizeZ / 2;
        IReadOnlyList<(int X, int Z)> places = world.Around ?? [(middleX, middleZ), (middleX + (world.MapSizeX / 9), middleZ), (middleX - (world.MapSizeX / 7), middleZ + (world.MapSizeZ / 5))];
        foreach ((int px, int pz) in places)
        {
            foreach (int step in (int[])[1, 13])
            {
                for (int z = 0; z < Side; z++)
                {
                    for (int x = 0; x < Side; x++)
                        yield return (Math.Clamp(px + (x * step), 0, world.MapSizeX - 1), Math.Clamp(pz + (z * step), 0, world.MapSizeZ - 1));
                }
            }
        }

        yield return (0, 0);
        yield return (world.MapSizeX - 1, 0);
        yield return (0, world.MapSizeZ - 1);
        yield return (world.MapSizeX - 1, world.MapSizeZ - 1);
    }

    private static string Name(RegionMapKind kind) => kind.ToString().ToLowerInvariant();

    private static string Place((int X, int Z) column) => string.Create(CultureInfo.InvariantCulture, $"column {column.X}, {column.Z}");
}
