using System.Collections.Generic;
using AlgernonsTerrainSampler.Supported.Watersheds;

namespace AlgernonsTerrainSampler.Tests;

public class WatershedsSlopeSeedTests
{
    // Written down, so that a change to the hash, which would move the eroded land and throw away every saved tile, shows.
    [Theory]
    [InlineData(0, 0, 0, 0, 392708813)]
    [InlineData(601894216, 64000, 64000, 8, -2124693442)]
    [InlineData(-1, -5, 7, 64, -1165844158)]
    public void A_seed_is_the_same_in_every_process(int worldSeed, int x, int z, int size, int seed)
        => Assert.Equal(seed, WatershedsSlopeSeed.Seed(worldSeed, x, z, size));

    [Fact]
    public void Places_beside_each_other_get_different_seeds()
    {
        HashSet<int> seen = [];
        for (int z = 0; z < 128; z++)
        {
            for (int x = 0; x < 128; x++)
                _ = seen.Add(WatershedsSlopeSeed.Seed(601894216, 64000 + x, 64000 + z, 8));
        }

        Assert.InRange(seen.Count, (128 * 128) - 2, 128 * 128);
    }
}
