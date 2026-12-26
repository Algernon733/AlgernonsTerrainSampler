using System.Reflection;
using AlgernonsTerrainSampler.Modules;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Tests;

/// <summary>The registry of modules, and how the ones at work are sorted by their parts.</summary>
public class TerrainModulesTests
{
    private readonly List<string> log = [];

    // A server with no mods and no world generation: enough to register and open modules on.
    private ICoreServerAPI Server(ChunkColumnGenerationDelegate? builder = null)
    {
        ILogger logger = StandIn.Of<ILogger>((name, args) =>
        {
            if (name is "Warning" or "Notification")
                this.log.Add(args is [string format, object[] rest] ? string.Format(format, rest) : string.Join(" ", args ?? []));
            return null;
        });
        IModLoader mods = StandIn.Of<IModLoader>((name, _) => name switch
        {
            "get_Systems" => Array.Empty<ModSystem>(),
            "get_Mods" => Array.Empty<Mod>(),
            "IsModEnabled" => false,
            _ => null,
        });
        return StandIn.Of<ICoreServerAPI>((name, _) => name switch
        {
            "get_Logger" => logger,
            "get_ModLoader" => mods,
            "get_Event" when builder != null => StandIn.Of<IServerEventAPI>((_, _) => StandIn.Of<IWorldGenHandler>((_, _) => Handlers(builder))),
            _ => null,
        });
    }

    private static List<ChunkColumnGenerationDelegate>[] Handlers(ChunkColumnGenerationDelegate builder)
    {
        List<ChunkColumnGenerationDelegate>[] passes = [.. Enumerable.Range(0, (int)EnumWorldGenPass.Done + 1).Select(_ => new List<ChunkColumnGenerationDelegate>())];
        passes[(int)EnumWorldGenPass.Terrain].Add(builder);
        return passes;
    }

    private TerrainModules Started()
    {
        TerrainModules modules = new();
        modules.StartServerSide(this.Server());
        return modules;
    }

    private sealed class Module(string name, Func<WorldTerrain?> open, double order = 0.5) : TerrainModule
    {
        public bool Closed { get; private set; }

        public override string Name => name;

        public override double Order => order;

        public override WorldTerrain? Open(ModuleWorld world) => open();

        public override void Close() => this.Closed = true;
    }

    private class Land(string fingerprint = "1", bool anyThread = true) : WorldTerrain, IBuildsLand
    {
        public bool Disposed { get; private set; }

        public override string Fingerprint => fingerprint;

        public override bool AnyThread => anyThread;

        public int Height(int worldX, int worldZ) => 100;

        public override void Dispose()
        {
            this.Disposed = true;
            base.Dispose();
        }
    }

    private sealed class Painter(string fingerprint) : WorldTerrain, IPaintsMaps
    {
        public override string Fingerprint => fingerprint;

        public void Paint(RegionMapKind kind, IntDataMap2D map, int regionX, int regionZ) => map.Data[0] = (map.Data[0] * 10) + int.Parse(fingerprint);
    }

    private sealed class Lowered : WorldTerrain, IChangesGenTerra
    {
        public override string Fingerprint => "lowered";

        public bool BuildsBeforeForcedPlaces => true;
    }

    private sealed class Rivers : WorldTerrain, ICutsRivers
    {
        public override string Fingerprint => "rivers";

        public int Seed => 1;

        public IRiversOfChunk ForChunk(int chunkX, int chunkZ) => throw new NotSupportedException();
    }

    private sealed class Gated(object gate) : WorldTerrain
    {
        public override string Fingerprint => "gated";

        public override object? MapsLock => gate;
    }

    [Fact]
    public void The_lock_one_mod_makes_maps_under_is_the_one_the_sampler_takes()
    {
        object gate = new();

        Assert.Same(gate, new RunningModules([("Land", new Land()), ("Gated", new Gated(gate))], [], null).MapsLock);
        Assert.Null(new RunningModules([("Land", new Land())], [], null).MapsLock);
    }

    [Fact]
    public void A_world_without_terrain_mods_has_no_modules()
    {
        TerrainModules modules = this.Started();
        modules.BeforeGenerators();
        _ = modules.Open();

        Assert.Empty(modules.Followed);
        Assert.Empty(modules.Running.Unknown);
        Assert.Empty(modules.Running.Fingerprint);
        Assert.False(modules.Running.KnowTheLand);
        Assert.Empty(this.log);
    }

    [Fact]
    public void A_module_takes_the_place_of_one_with_its_name_the_samplers_own_included()
    {
        TerrainModules modules = this.Started();
        modules.Register(new Module("Mine", () => new Land("old")));
        modules.Register(new Module("mine", () => new Land("new")));
        modules.Register(new Module("Watersheds", () => new Painter("7")));
        modules.BeforeGenerators();
        _ = modules.Open();

        Assert.Equal(["mine", "Watersheds"], modules.Followed.Select(module => module.Name));
        Assert.Equal("new", modules.Followed[0].Terrain.Fingerprint);
    }

    [Fact]
    public void A_module_that_comes_too_late_is_told_so()
    {
        TerrainModules modules = this.Started();
        modules.BeforeGenerators();
        Assert.Throws<InvalidOperationException>(() => modules.Register(new Module("Late", () => null)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_mod_its_module_cannot_make_sense_of_is_named_and_the_rest_go_on(bool emptyFingerprint)
    {
        TerrainModules modules = this.Started();
        modules.Register(new Module("Broken", () => emptyFingerprint ? new Land("") : throw new MissingMemberException("it has no Height")));
        modules.Register(new Module("Good", () => new Painter("1")));
        modules.BeforeGenerators();
        _ = modules.Open();

        Assert.Equal(["Broken"], modules.Running.Unknown);
        Assert.Equal(["Good"], modules.Followed.Select(module => module.Name));
        Assert.Contains(this.log, line => line.Contains("Broken"));
        Assert.Equal("Broken", LandMakers.Unknown(this.Server(), modules.Running));
    }

    [Fact]
    public void Modules_paint_in_their_order()
    {
        TerrainModules modules = this.Started();
        modules.Register(new Module("a", () => new Painter("3"), order: 0.9));
        modules.Register(new Module("b", () => new Painter("1"), order: 0.1));
        modules.Register(new Module("c", () => new Painter("2")));
        modules.BeforeGenerators();
        _ = modules.Open();
        IntDataMap2D map = new() { Data = new int[1], Size = 1 };
        modules.Running.Paint(RegionMapKind.Climate, map, 0, 0);

        Assert.Equal(123, map.Data[0]);
    }

    [Fact]
    public void Of_two_that_build_the_land_the_first_is_followed_and_the_log_says_so()
    {
        TerrainModules modules = this.Started();
        modules.Register(new Module("Second", () => new Land("2")));
        modules.Register(new Module("First", () => new Land("1")));
        modules.BeforeGenerators();
        _ = modules.Open();

        Assert.Equal("First", modules.Running.NameOf(modules.Running.Land!));
        Assert.Contains(this.log, line => line.Contains("First and Second"));
    }

    [Fact]
    public void Opening_again_gives_the_old_ones_back_to_be_disposed()
    {
        TerrainModules modules = this.Started();
        Module module = new("Mine", () => new Land());
        modules.Register(module);
        modules.BeforeGenerators();
        _ = modules.Open();
        Land first = (Land)modules.Followed[0].Terrain;
        RunningModules before = modules.Open();

        Assert.False(first.Disposed);
        TerrainModules.DisposeOf(before, null);
        Land second = (Land)modules.Followed[0].Terrain;
        Assert.True(first.Disposed);
        Assert.False(second.Disposed);

        modules.Dispose();
        Assert.True(second.Disposed);
        Assert.True(module.Closed);
    }

    private sealed class Whole : WorldTerrain, ISamplesColumns
    {
        public override string Fingerprint => "whole";

        public TerrainColumnSample? Sample(int worldX, int worldZ) => null;

        public int Height(int worldX, int worldZ) => 100;
    }

    private sealed class Raised : WorldTerrain, IReshapesLand
    {
        public override string Fingerprint => "raised";

        public int Reshape(int worldX, int worldZ, int height) => height + 1;
    }

    [Fact]
    public void A_module_there_is_no_room_for_is_not_passed_over_in_silence()
    {
        List<string> said = [];
        Assert.Equal(["Hills"], new RunningModules([("Whole", new Whole()), ("Hills", new Raised())], [], said.Add).Unknown);
        Assert.Contains(said, line => line.Contains("Hills") && line.Contains("Whole"));
        Assert.Equal(["Other"], new RunningModules([("Mine", new Land()), ("Other", new Land())], [], null).Unknown);
        Assert.Equal(["Mine"], new RunningModules([("Mine", new Land()), ("Whole", new Whole())], [], null).Unknown);

        // Hills on land that a mod has made are what the part is for.
        Assert.Empty(new RunningModules([("Mine", new Land()), ("Hills", new Raised()), ("Painter", new Painter("1"))], [], null).Unknown);
    }

    private sealed class Maps : WorldTerrain, IMakesMaps
    {
        public override string Fingerprint => "maps";

        public MapLayerBase? Generator(RegionMapKind kind) => null;

        public List<XZ>? RequiredLand => null;
    }

    // Far terrain is made of what the first of two says: where nobody knows whether that is the land, none is better.
    [Fact]
    public void Two_that_want_the_same_deep_part_leave_the_land_unknown()
    {
        Assert.Equal(["Second"], new RunningModules([("First", new Lowered()), ("Second", new Lowered())], [], null).Unknown);
        Assert.Equal(["Second"], new RunningModules([("First", new Maps()), ("Second", new Maps())], [], null).Unknown);
        Assert.Empty(new RunningModules([("First", new Maps()), ("Second", new Lowered()), ("Whole", new Whole())], [], null).Unknown);
    }

    // Terra Prety's early look at the landforms is GenTerra's: Rivers has a generator of its own, which reads them when they are done.
    [Fact]
    public void The_flat_ground_of_story_places_is_only_left_out_where_the_games_generator_runs()
    {
        Assert.True(new RunningModules([("Lowered", new Lowered())], [], null).BuildsBeforeForcedPlaces);
        Assert.False(new RunningModules([("Rivers", new Rivers()), ("Lowered", new Lowered())], [], null).BuildsBeforeForcedPlaces);
        Assert.False(RunningModules.None.BuildsBeforeForcedPlaces);
    }

    // A mod that has taken GenTerra's place, and one that comes before it.
    private sealed class Aside(Assembly mod) : WorldTerrain, ILeavesTheLand
    {
        public Assembly Mod => mod;

        public override string Fingerprint => "aside";

        public override bool KnowsTheLand => true;
    }

    [Fact]
    public void A_mod_that_leaves_this_world_to_the_game_does_not_answer_for_one_that_does_not()
    {
        ICoreServerAPI server = this.Server(_ => { });   // built by this assembly
        RunningModules Running(Assembly mod) => new([("Aside", new Aside(mod))], [], null);

        Assert.Null(LandMakers.Unknown(server, Running(typeof(TerrainModulesTests).Assembly)));
        Assert.NotNull(LandMakers.Unknown(server, Running(typeof(string).Assembly)));
        Assert.Null(LandMakers.Unknown(this.Server(), Running(typeof(string).Assembly)));   // nobody else builds it
    }

    [Fact]
    public void Whose_land_is_unknown_and_who_needs_the_main_thread_is_known_once_the_world_has_settled()
    {
        TerrainModules modules = this.Started();
        modules.Register(new Module("Broken", () => throw new MissingMemberException("it has no Height")));
        modules.Register(new Module("Slow", () => new Land("1", anyThread: false)));
        modules.BeforeGenerators();
        _ = modules.Open();
        modules.Settled();

        Assert.Equal("Broken", modules.UnknownLandMaker);
        Assert.Equal("Slow", modules.OnlyOnMainThread);
    }

    private sealed class Trouble(bool settling, bool disposing) : WorldTerrain, IPaintsMaps
    {
        public override string Fingerprint => "trouble";

        public void Paint(RegionMapKind kind, IntDataMap2D map, int regionX, int regionZ) => Assert.True(RunningModules.IsPainting);

        public override void Settled()
        {
            if (settling)
                throw new InvalidOperationException("no generator");
        }

        public override void Dispose()
        {
            if (disposing)
                throw new InvalidOperationException("already gone");
        }
    }

    [Fact]
    public void One_that_fails_as_the_world_settles_is_unknown_and_the_rest_go_on()
    {
        TerrainModules modules = this.Started();
        modules.Register(new Module("Broken", () => new Trouble(settling: true, disposing: false)));
        modules.Register(new Module("Good", () => new Painter("1")));
        modules.BeforeGenerators();
        _ = modules.Open();
        modules.Settled();

        Assert.Equal(["Broken"], modules.NotFollowed);
        Assert.Contains(this.log, line => line.Contains("Broken") && line.Contains("no generator"));
        Assert.Contains(this.log, line => line.Contains("Good is followed"));
    }

    [Fact]
    public void One_that_fails_to_clear_up_does_not_keep_the_others_from_it()
    {
        TerrainModules modules = this.Started();
        Land land = new();
        Module last = new("Last", () => land);
        modules.Register(new Module("Broken", () => new Trouble(settling: false, disposing: true), order: 0.1));
        modules.Register(last);
        modules.BeforeGenerators();
        _ = modules.Open();
        modules.Dispose();

        Assert.True(land.Disposed);
        Assert.True(last.Closed);
    }

    [Fact]
    public void Painting_is_known_as_such_and_only_while_it_lasts()
    {
        RunningModules running = new([("Painter", new Trouble(settling: false, disposing: false))], [], null);
        Assert.False(RunningModules.IsPainting);
        running.Paint(RegionMapKind.Climate, new IntDataMap2D { Data = new int[1], Size = 1 }, 0, 0);
        Assert.False(RunningModules.IsPainting);
    }

    // Tiles are kept under the identity the server started with: /wgen regen must not put other land among them.
    [Theory]
    [InlineData("1", null)]
    [InlineData("2", "other land")]
    [InlineData("", "could not be followed")]
    public void Generators_started_anew_must_make_the_same_land_for_it_to_be_kept(string fingerprint, string? expected)
    {
        string now = "1";
        TerrainModules modules = this.Started();
        modules.Register(new Module("Mine", () => new Land(now)));
        modules.BeforeGenerators();
        _ = modules.Open();
        Assert.False(modules.StartedAnew());   // the first start, which the sampler settles itself
        Assert.DoesNotContain(this.log, line => line.Contains("is followed"));
        modules.Settled();
        Assert.Null(modules.NotAsStarted);

        now = fingerprint;
        _ = modules.Open();
        Assert.True(modules.StartedAnew());
        if (expected == null)
            Assert.Null(modules.NotAsStarted);
        else
            Assert.Contains(expected, modules.NotAsStarted);

        // And back, once it does again.
        now = "1";
        _ = modules.Open();
        Assert.True(modules.StartedAnew());
        Assert.Null(modules.NotAsStarted);
    }

    [Fact]
    public void Fingerprints_tell_every_set_of_modules_apart()
    {
        static string Of(params (string, WorldTerrain)[] opened) => new RunningModules(opened, [], null).Fingerprint;
        string[] all =
        [
            Of(),
            Of(("a", new Land("1"))),
            Of(("a", new Land("2"))),
            Of(("b", new Land("1"))),
            Of(("a", new Land("1")), ("b", new Painter("1"))),
            Of(("a", new Land("1;1:b=1:1"))),
        ];
        Assert.Equal(all.Length, all.Distinct().Count());
    }

    [Fact]
    public void Who_knows_the_land_and_who_needs_the_main_thread()
    {
        RunningModules running = new([("Land", new Land("1", anyThread: false)), ("Painter", new Painter("1"))], [], null);
        Assert.True(running.KnowTheLand);
        Assert.Equal(["Land"], running.MainThreadOnly);

        // A mod that only changes the game's own generator does not say who builds the land.
        Assert.False(new RunningModules([("Lowered", new Lowered())], [], null).KnowTheLand);
    }

    // As a mod that does not refer to the sampler calls it: docs/modules.md, "Without a reference".
    [Fact]
    public void Land_can_be_registered_through_dynamic()
    {
        TerrainModules modules = this.Started();
        dynamic sampler = modules;
        sampler.RegisterLand(
            "Mine",
            (System.Func<ICoreServerAPI, string?>)(api => "mine 1"),
            (System.Func<int, int, int>)((x, z) => x + z),
            (System.Func<int, int, int, string?>)((x, z, height) => height > 5 ? "game:rock-chert" : null),
            true,
            false);
        sampler.RegisterLand("Other", (System.Func<ICoreServerAPI, string?>)(api => null), (System.Func<int, int, int>)((x, z) => 0));
        modules.BeforeGenerators();
        _ = modules.Open();

        (string name, WorldTerrain terrain) = Assert.Single(modules.Followed);
        Assert.Equal("Mine", name);
        Assert.Equal("mine 1", terrain.Fingerprint);
        Assert.True(terrain.AnyThread);
        Assert.Equal(7, modules.Running.Land!.Height(3, 4));
        Assert.False(modules.Running.Land.GameRaisesSeaFloor);
        Assert.Equal("game:rock-chert", Assert.Single(modules.Running.Rocks).TopRock(0, 0, 6));
        Assert.Null(modules.Running.Rocks[0].TopRock(0, 0, 5));
    }
}
