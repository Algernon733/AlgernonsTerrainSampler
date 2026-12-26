using System;
using AlgernonsTerrainSampler.Terrain;
using Vintagestory.ServerMods;

namespace AlgernonsTerrainSampler.Tests;

/// <summary>The sampler's landform weights against the game's own, which it must match to the bit.</summary>
public class LandformWeightsTests
{
    [Theory]
    [InlineData(2, 1)]
    [InlineData(12, 2)]
    [InlineData(60, 4)]
    public void Weights_are_the_games_to_the_bit(int landforms, int blur)
    {
        const int size = 42, padding = 5;
        Random random = new(landforms);
        int[] map = new int[size * size];
        for (int i = 0; i < map.Length; i++)
            map[i] = i > 0 && random.Next(3) > 0 ? map[i - 1] : random.Next(landforms);
        LerpedWeightedIndex2DMap game = new(map, size, blur, padding, padding);

        for (int i = 0; i < 20_000; i++)
        {
            float x = random.NextSingle() * (size - (2 * padding)), z = random.NextSingle() * (size - (2 * padding));
            if (i % 7 == 0)
                (x, z) = (MathF.Round(x * 2f) / 2f, MathF.Round(z * 2f) / 2f);

            WeightedIndex[] expected = game[x, z];
            ReadOnlySpan<WeightedIndex> actual = LandformWeights.Sum(game, x, z);
            Assert.Equal(expected.Length, actual.Length);
            for (int k = 0; k < expected.Length; k++)
            {
                Assert.Equal(expected[k].Index, actual[k].Index);
                Assert.Equal(BitConverter.SingleToInt32Bits(expected[k].Weight), BitConverter.SingleToInt32Bits(actual[k].Weight));
            }
        }
    }

    [Fact]
    public void The_game_answers_from_them_when_told_to_and_as_before_afterwards()
    {
        LerpedWeightedIndex2DMap game = new([.. Enumerable.Range(0, 400).Select(i => i * 7 % 11)], 20, 2, 3, 3);
        WeightedIndex[] before = game[4.3f, 6.8f];
        Assert.True(LandformWeights.Settle());
        long garbage;
        try
        {
            LandformWeights.AnswerForTheGame();
            Assert.True(LandformWeights.Settle());
            Assert.Equal(before, game[4.3f, 6.8f]);
            long start = GC.GetAllocatedBytesForCurrentThread();
            _ = game[4.3f, 6.8f];
            garbage = GC.GetAllocatedBytesForCurrentThread() - start;
        }
        finally
        {
            LandformWeights.Remove();
        }

        Assert.InRange(garbage, 1, 200);
        Assert.Equal(before, game[4.3f, 6.8f]);
    }

    [Fact]
    public void The_sums_are_done_here_on_this_version_of_the_game() => Assert.True(LandformWeights.Settle());
}
