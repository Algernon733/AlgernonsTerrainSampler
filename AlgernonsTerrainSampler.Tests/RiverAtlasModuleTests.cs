using System.Collections.Concurrent;
using System.Reflection;
using AlgernonsTerrainSampler.Modules;
using AlgernonsTerrainSampler.Supported.RiverAtlas;
using RiverAtlas;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Tests
{
    /// <summary>The module beside a stand-in for the mod that has the parts of it the module asks.</summary>
    public class RiverAtlasModuleTests
    {
        private static ModuleWorld World(params ModSystem[] systems) => World(null, null, systems);

        // Beside another mod, and with something else than the game's generator building the land.
        private static ModuleWorld World(string? beside, ChunkColumnGenerationDelegate? builder, params ModSystem[] systems)
        {
            IModLoader mods = StandIn.Of<IModLoader>((name, args) => name switch
            {
                "get_Systems" => systems,
                "IsModEnabled" => (string?)args![0] == beside,
                "GetMod" => new Another(),
                _ => null,
            });
            List<ChunkColumnGenerationDelegate>[] passes = [.. Enumerable.Range(0, (int)EnumWorldGenPass.Done + 1).Select(_ => new List<ChunkColumnGenerationDelegate>())];
            if (builder != null)
                passes[(int)EnumWorldGenPass.Terrain].Add(builder);
            return new ModuleWorld(StandIn.Of<ICoreServerAPI>((name, _) => name switch
            {
                "get_ModLoader" => mods,
                "get_Event" when builder != null => StandIn.Of<IServerEventAPI>((_, _) => StandIn.Of<IWorldGenHandler>((_, _) => passes)),
                _ => null,
            }), "River Atlas");
        }

        private sealed class Another : Mod;

        private sealed class OtherGenerator
        {
            public void Build(IChunkColumnGenerateRequest request) => _ = this;
        }

        private static WorldTerrain Started(Settings settings)
        {
            WorldTerrain terrain = new RiverAtlasModule().Open(World(new RiverMod(settings)))!;
            terrain.Settled();
            return terrain;
        }

        [Fact]
        public void It_has_nothing_to_do_where_the_mod_raises_nothing()
        {
            Assert.Null(new RiverAtlasModule().Open(World()));
            Assert.Null(new RiverAtlasModule().Open(World(new RiverMod(null))));
            Assert.Null(new RiverAtlasModule().Open(World(new RiverMod(new Settings { CoastalRise = 0 }))));
        }

        [Fact]
        public void It_raises_the_ground_from_any_thread()
        {
            WorldTerrain terrain = Started(new Settings());
            IReshapesLand land = Assert.IsAssignableFrom<IReshapesLand>(terrain);
            ConcurrentBag<int> wrong = [];

            _ = Parallel.For(0, 20_000, new ParallelOptions { MaxDegreeOfParallelism = 16 }, i =>
            {
                if (land.Reshape(i, 3, 120 + (i % 7)) != NativeTerrain.Raised(i, 3, 120 + (i % 7), 128))
                    wrong.Add(i);
            });

            Assert.True(terrain.AnyThread);
            Assert.Empty(wrong);
        }

        [Fact]
        public void A_lake_bed_is_raised_as_far_as_its_water()
        {
            IReshapesLand land = (IReshapesLand)Started(new Settings());

            // Water that stands 18 blocks above the sea, and the sea itself.
            Assert.Equal(100 + 18, land.Reshape(InlandLakes.Raised, 5, 100));
            Assert.Equal(100, land.Reshape(InlandLakes.Raised + 1, 5, 100));
            Assert.Equal(100, ((IReshapesLand)Started(new Settings { Landscape = false })).Reshape(InlandLakes.Raised, 5, 100));
        }

        [Fact]
        public void It_raises_nothing_where_another_mod_builds_the_land()
        {
            Assert.Null(new RiverAtlasModule().Open(World("watersheds", null, new RiverMod(new Settings()))));

            WorldTerrain beside = new RiverAtlasModule().Open(World("rivers", new OtherGenerator().Build, new RiverMod(new Settings())))!;
            string before = beside.Fingerprint;
            beside.Settled();
            Assert.Equal(120, ((IReshapesLand)beside).Reshape(5, 3, 120));
            Assert.NotEqual(before, beside.Fingerprint);

            WorldTerrain game = new RiverAtlasModule().Open(World("rivers", Delegate.CreateDelegate(typeof(ChunkColumnGenerationDelegate), new GenTerra(), typeof(GenTerra).GetMethod("OnChunkColumnGen", BindingFlags.Instance | BindingFlags.NonPublic)!) as ChunkColumnGenerationDelegate, new RiverMod(new Settings())))!;
            game.Settled();
            Assert.Equal(NativeTerrain.Raised(5, 3, 120, 128), ((IReshapesLand)game).Reshape(5, 3, 120));
        }

        [Fact]
        public void It_does_not_answer_before_the_generators_have_started()
            => Assert.Throws<InvalidOperationException>(() => ((IReshapesLand)new RiverAtlasModule().Open(World(new RiverMod(new Settings())))!).Reshape(1, 1, 120));

        [Fact]
        public void The_fingerprint_has_every_setting_and_the_story_places()
        {
            string plain = Started(new Settings()).Fingerprint;

            Assert.Equal(plain, Started(new Settings()).Fingerprint);
            Assert.NotEqual(plain, Started(new Settings { CoastalRise = 64 }).Fingerprint);
            Assert.NotEqual(plain, Started(new Settings { Landscape = false }).Fingerprint);
            Assert.NotEqual(plain, Started(new Settings { StoryZones = [new(1, 2, 3)] }).Fingerprint);
            Assert.NotEqual(Started(new Settings { StoryZones = [new(1, 2, 4)] }).Fingerprint, Started(new Settings { StoryZones = [new(1, 2, 3)] }).Fingerprint);
        }

        [Fact]
        public void It_hands_on_the_lock_the_mod_makes_maps_under()
            => Assert.Same(NativeTerrain.MapGate, Started(new Settings()).MapsLock);

        [Fact]
        public void What_goes_wrong_in_the_mod_is_said_as_it_was()
        {
            WorldTerrain terrain = new RiverAtlasModule().Open(World(new RiverMod(new Settings { CoastalRise = -1 })))!;

            Assert.Equal("no such rise", Assert.Throws<NotSupportedException>(terrain.Settled).Message);
        }
    }
}

namespace RiverAtlas
{
    public sealed class RiverMod : ModSystem
    {
        private readonly Settings? options;

        internal RiverMod(Settings? options) => this.options = options;

        public override string ToString() => $"{this.options}";
    }

    internal readonly record struct StoryZone(int X, int Z, int Radius);

    internal sealed record Settings
    {
        public int CoastalRise { get; init; } = 128;

        internal bool Landscape { get; init; } = true;

        internal StoryZone[] StoryZones { get; init; } = [];
    }

    /// <summary>One column at a time, as the mod's own.</summary>
    internal sealed class NativeTerrain
    {
        internal static readonly object MapGate = new();

        private readonly InlandLakes? lakes;
        private readonly int rise;
        private int inside;

        public NativeTerrain(ICoreServerAPI api, Settings settings, bool estimatesOnly = false, NativeTerrain? surveySource = null)
        {
            if (settings.CoastalRise < 0)
                throw new NotSupportedException("no such rise");

            ArgumentNullException.ThrowIfNull(api);
            this.rise = estimatesOnly && surveySource == null ? settings.CoastalRise : 0;
            this.lakes = settings.Landscape ? new InlandLakes() : null;
        }

        public int Sea { get; } = 110;

        public static int Raised(int x, int z, int height, int rise) => height + ((x * 7) % 40) + (z % 5) + (rise / 4);

        public override string ToString() => $"{this.lakes}";

        private int BankHeight(int x, int z, int y)
        {
            if (Interlocked.Increment(ref this.inside) != 1)
                throw new InvalidOperationException("two threads at once");

            Thread.SpinWait(50);
            int height = Raised(x, z, y, this.rise);
            _ = Interlocked.Decrement(ref this.inside);
            return height;
        }
    }

    internal sealed class InlandLakes
    {
        public const int Raised = 40;

        public int CoastalSurface(int x, int z) => x == Raised && z >= 0 ? 128 : 0;
    }
}
