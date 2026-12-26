#nullable enable
using System;

namespace ExampleHills;

/// <summary>
/// Where the hills are and how high: the one place that knows. The generator builds them from this and the sampler's module
/// answers from it, so the two cannot come apart.
/// </summary>
/// <remarks>
/// It depends on nothing but the world's seed, and keeps nothing, so any thread may ask in any order. A mod whose land is
/// worked out inside its chunk generator should move the working out into a class like this one first: that is most of what
/// it takes to be sampled.
/// </remarks>
public sealed class HillShape(int seed, int seaLevel, int mapSizeY)
{
    private const int Spacing = 256;
    private const int Highest = 48;

    /// <summary>The height a column ends with, given the game's own. Hills stand on dry land only.</summary>
    public int Raised(int x, int z, int height)
    {
        if (height < seaLevel)
            return height;

        double hill = this.Hill(x, z) * Highest;
        return Math.Max(height, Math.Min(height + (int)hill, mapSizeY - 8));
    }

    // From 0 to 1: random values at the corners of a grid, with a smooth way from one to the next, and only their upper half.
    private double Hill(int x, int z)
    {
        int gridX = Math.DivRem(x, Spacing, out int inX), gridZ = Math.DivRem(z, Spacing, out int inZ);
        double tx = Smooth((double)inX / Spacing), tz = Smooth((double)inZ / Spacing);
        double north = Mix(this.Corner(gridX, gridZ), this.Corner(gridX + 1, gridZ), tx);
        double south = Mix(this.Corner(gridX, gridZ + 1), this.Corner(gridX + 1, gridZ + 1), tx);
        return Math.Max(0, (Mix(north, south, tz) * 2) - 1);
    }

    private double Corner(int gridX, int gridZ)
    {
        uint hash = ((uint)gridX * 0x9E3779B1u) ^ ((uint)gridZ * 0x85EBCA77u) ^ (uint)seed;
        hash = (hash ^ (hash >> 15)) * 0x2C1B3C6Du;
        hash = (hash ^ (hash >> 12)) * 0x297A2D39u;
        return (hash ^ (hash >> 15)) / (double)uint.MaxValue;
    }

    private static double Smooth(double t) => t * t * (3 - (2 * t));

    private static double Mix(double a, double b, double t) => a + ((b - a) * t);
}
