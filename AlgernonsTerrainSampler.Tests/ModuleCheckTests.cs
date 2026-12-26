using AlgernonsTerrainSampler.Modules;
using Vintagestory.API.Datastructures;

namespace AlgernonsTerrainSampler.Tests;

/// <summary>The kit module authors test with: that it passes a good module and catches each kind of bad one.</summary>
public class ModuleCheckTests
{
    private static readonly ModuleCheck.World World = new();

    private static ModuleCheck.Finding Of(WorldTerrain terrain, string check) => ModuleCheck.Run(terrain, World).Single(finding => finding.Check == check);

    private sealed class Land(Func<int, int, int> height, string fingerprint = "land 1", bool anyThread = true) : WorldTerrain, IBuildsLand
    {
        public override string Fingerprint => fingerprint;

        public override bool AnyThread => anyThread;

        public int Height(int worldX, int worldZ) => height(worldX, worldZ);
    }

    private static int Smooth(int x, int z) => 120 + (x / 7 % 20) + (z / 9 % 13);

    [Fact]
    public void A_good_module_passes_every_check()
        => Assert.All(ModuleCheck.Run(new Land(Smooth), World), finding => Assert.True(finding.Result == ModuleCheck.Result.Passed, finding.ToString()));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void An_empty_fingerprint_fails(string fingerprint)
        => Assert.Equal(ModuleCheck.Result.Failed, Of(new Land(Smooth, fingerprint), "fingerprint").Result);

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    [InlineData(-3)]
    public void A_height_outside_the_world_fails(int height)
        => Assert.Equal(ModuleCheck.Result.Failed, Of(new Land((_, _) => height), "heights").Result);

    [Fact]
    public void An_exception_fails_and_says_where()
    {
        ModuleCheck.Finding finding = Of(new Land((x, z) => x == 0 && z == 0 ? throw new InvalidOperationException("no corner") : 120), "every column");
        Assert.Equal(ModuleCheck.Result.Failed, finding.Result);
        Assert.Contains("0, 0", finding.Detail);
        Assert.Contains("no corner", finding.Detail);
    }

    [Fact]
    public void Answers_that_go_by_what_was_asked_before_fail()
    {
        int last = 0;
        Land terrain = new((x, z) =>
        {
            int height = 120 + (last % 3);
            last = x;
            return height;
        }, anyThread: false);
        Assert.Equal(ModuleCheck.Result.Failed, Of(terrain, "any order").Result);
    }

    // One buffer for every thread: right as long as one thread asks at a time.
    [Fact]
    public void A_buffer_shared_between_threads_fails()
    {
        int[] shared = new int[2];
        Land terrain = new((x, z) =>
        {
            shared[0] = x;
            shared[1] = z;
            Thread.SpinWait(20);
            return Smooth(shared[0], shared[1]);
        });
        IReadOnlyList<ModuleCheck.Finding> findings = ModuleCheck.Run(terrain, World);
        Assert.Equal(ModuleCheck.Result.Passed, findings.Single(finding => finding.Check == "any order").Result);
        Assert.Equal(ModuleCheck.Result.Failed, findings.Single(finding => finding.Check == "any thread").Result);
    }

    [Fact]
    public void The_main_thread_only_is_a_warning_and_other_threads_are_not_tried()
    {
        int home = Environment.CurrentManagedThreadId;
        Land terrain = new((x, z) => Environment.CurrentManagedThreadId == home ? Smooth(x, z) : throw new InvalidOperationException("another thread"), anyThread: false);
        Assert.Equal(ModuleCheck.Result.Warning, Of(terrain, "any thread").Result);
    }

    [Fact]
    public void Much_garbage_is_a_warning()
        => Assert.Equal(ModuleCheck.Result.Warning, Of(new Land((x, z) => Smooth(x, z) + (new byte[4096].Length - 4096)), "garbage").Result);

    private sealed class Nothing : WorldTerrain
    {
        public override string Fingerprint => "nothing";
    }

    [Fact]
    public void A_module_with_no_part_fails()
        => Assert.Equal(ModuleCheck.Result.Failed, Of(new Nothing(), "parts").Result);

    private sealed class Painter(Action<IntDataMap2D, int> paint) : WorldTerrain, IPaintsMaps
    {
        private int asked;

        public override string Fingerprint => "painter";

        public void Paint(RegionMapKind kind, IntDataMap2D map, int regionX, int regionZ) => paint(map, this.asked++);
    }

    [Fact]
    public void Painting_the_same_twice_passes()
        => Assert.Equal(ModuleCheck.Result.Passed, Of(new Painter((map, _) => map.Data[3] = 7), "painting").Result);

    [Fact]
    public void Painting_that_changes_from_one_time_to_the_next_fails()
        => Assert.Equal(ModuleCheck.Result.Failed, Of(new Painter((map, asked) => map.Data[3] = asked), "painting").Result);

    [Fact]
    public void Painting_that_gives_the_map_another_size_fails()
        => Assert.Equal(ModuleCheck.Result.Failed, Of(new Painter((map, _) => map.Data = new int[4]), "painting").Result);

    // The sampler may hold the values themselves by then.
    [Fact]
    public void Painting_that_gives_the_map_other_data_of_the_same_size_fails()
        => Assert.Equal(ModuleCheck.Result.Failed, Of(new Painter((map, _) => map.Data = (int[])map.Data.Clone()), "painting").Result);

    [Fact]
    public void Painting_that_only_one_thread_at_a_time_can_do_fails()
    {
        int home = Environment.CurrentManagedThreadId;
        Assert.Equal(ModuleCheck.Result.Failed, Of(new Painter((map, _) => map.Data[3] = Environment.CurrentManagedThreadId == home ? 7 : 8), "painting").Result);
    }

    // What one had worked out is no help to the next: the server has been started again.
    [Fact]
    public void Answers_that_change_with_a_new_one_fail()
    {
        int made = 0;
        WorldTerrain Make()
        {
            int mine = made++;
            return new Land((x, z) => Smooth(x, z) + mine);
        }

        Assert.Equal(ModuleCheck.Result.Failed, ModuleCheck.Run(Make, World).Single(finding => finding.Check == "any order").Result);
        Assert.Equal(ModuleCheck.Result.Passed, Of(Make(), "any order").Result);
    }

    [Fact]
    public void Every_one_that_is_made_is_disposed()
    {
        int made = 0, disposed = 0;
        Assert.All(
            ModuleCheck.Run(() => { made++; return new Counted(() => disposed++); }, World),
            finding => Assert.NotEqual(ModuleCheck.Result.Failed, finding.Result));
        Assert.True(made > 1);
        Assert.Equal(made, disposed);
    }

    private sealed class Counted(Action disposed) : WorldTerrain, IBuildsLand
    {
        public override string Fingerprint => "counted";

        public int Height(int worldX, int worldZ) => Smooth(worldX, worldZ);

        public override void Dispose()
        {
            disposed();
            base.Dispose();
        }
    }

    private sealed class Raised(Func<int, int> reshape) : WorldTerrain, IReshapesLand
    {
        public override string Fingerprint => "raised";

        public int Reshape(int worldX, int worldZ, int height) => reshape(height);
    }

    // Right on a plain, out of the world on a mountain.
    [Fact]
    public void A_reshaper_is_asked_about_sea_floor_and_mountains_too()
    {
        ModuleCheck.Finding finding = Of(new Raised(height => height + 60), "heights");
        Assert.Equal(ModuleCheck.Result.Failed, finding.Result);
        Assert.Contains("264", finding.Detail);
        Assert.Equal(ModuleCheck.Result.Passed, Of(new Raised(height => Math.Min(height + 60, 250)), "heights").Result);
        Assert.Equal(ModuleCheck.Result.Failed, Of(new Raised(height => height < 100 ? 0 : height), "heights").Result);
    }

    [Fact]
    public void Land_that_is_one_height_everywhere_is_wondered_at()
    {
        Assert.Equal(ModuleCheck.Result.Warning, Of(new Land((_, _) => 110), "one height for all").Result);
        Assert.DoesNotContain(ModuleCheck.Run(new Land(Smooth), World), finding => finding.Check == "one height for all");
    }

    private sealed class Whole(int apart) : WorldTerrain, ISamplesColumns
    {
        public override string Fingerprint => "whole";

        public TerrainColumnSample? Sample(int worldX, int worldZ) => new TerrainColumnSample { Height = Smooth(worldX, worldZ) + apart };

        public int Height(int worldX, int worldZ) => Smooth(worldX, worldZ);
    }

    [Theory]
    [InlineData(0, ModuleCheck.Result.Passed)]
    [InlineData(1, ModuleCheck.Result.Failed)]
    public void A_sampler_of_columns_has_one_height(int apart, ModuleCheck.Result expected)
        => Assert.Equal(expected, Of(new Whole(apart), "one height").Result);
}
