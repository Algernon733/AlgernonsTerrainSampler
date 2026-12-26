using AlgernonsTerrainSampler.Modules;
using ExampleHillsSampler;

namespace ExampleHills.Tests;

public class HillsTests
{
    private static HillsTerrain Terrain(int seed) => new(new HillShape(seed, seaLevel: 110, mapSizeY: 256), "1.0.0");

    /// <summary>The rules every module keeps: the same answers in any order and to any thread, at every place of the map.</summary>
    [Fact]
    public void Keeps_the_rules_for_modules()
    {
        IReadOnlyList<ModuleCheck.Finding> findings = ModuleCheck.Run(() => Terrain(1234), new ModuleCheck.World());

        Assert.All(findings, finding => Assert.True(finding.Result != ModuleCheck.Result.Failed, finding.ToString()));
    }

    [Fact]
    public void Hills_stand_on_dry_land_only()
    {
        HillsTerrain terrain = Terrain(1234);
        for (int x = 0; x < 4096; x += 16)
        {
            Assert.Equal(90, terrain.Reshape(500000 + x, 500000, 90));
            Assert.InRange(terrain.Reshape(500000 + x, 500000, 120), 120, 168);
        }
    }

    /// <summary>Written down, so that a change to the hills that forgets the fingerprint shows.</summary>
    [Fact]
    public void The_hills_are_where_they_were()
        => Assert.Equal(Written, Enumerable.Range(0, 5).Select(i => Terrain(1234).Reshape(500000 + (i * 200), 500000, 120)));

    private static readonly int[] Written = [138, 141, 120, 120, 120];
}
