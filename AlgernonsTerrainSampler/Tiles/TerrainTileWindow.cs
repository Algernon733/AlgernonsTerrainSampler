#nullable enable
using System;

namespace AlgernonsTerrainSampler.Tiles;

/// <summary>
/// How many tiles one client may have been sent and not yet said it received: <see cref="TerrainTileProtocol.WindowTiles"/>
/// for a client on a slow connection, and as many as its connection carries in <see cref="WaitMilliseconds"/>, up to
/// <see cref="TerrainTileProtocol.MostWindowTiles"/>, for one on a faster.
/// </summary>
/// <remarks>
/// <para>Whatever the game sends a client meanwhile waits behind the tiles already handed to its socket. So the window is
/// a time, not a number: a tenth of a second of tiles, or two tiles where two take longer than that, as it always was.</para>
/// <para>How long the connection takes over a tile is worked out from the acknowledgements, which every client since 2.0.0
/// sends. It is no longer than the time since the tile before it arrived, or since it was sent if that is later, because
/// a connection carries one after the other. So that alone shows a connection to be fast. It does not show one to be slow:
/// a distant client's may have stood idle between the two. For that the tile must also have taken so much longer than the
/// quickest yet, as one that waits behind others does.</para>
/// <para>A tile sent with none ahead of it says nothing of how tiles queue, and is not counted. One that was quick is
/// counted only if it filled the window, and the window grows by one at a time, so it never grows past what has been
/// tried. A slow one counts for <see cref="WaitMilliseconds"/> at most, so a client that stops for a moment, as while it
/// loads, has its window back within a few tiles, and one whose connection fills up is down to two within six.</para>
/// </remarks>
internal sealed class TerrainTileWindow
{
    /// <summary>The most the game's own packets should wait behind tiles, where two tiles take no longer.</summary>
    public const double WaitMilliseconds = 100;

    // How much one tile counts for in the mean.
    private const double Weight = 1 / 8.0;

    private long quickest = long.MaxValue;
    private long lastReceived = long.MinValue;

    /// <summary>What a tile is thought to take of the connection, in milliseconds. At first, what makes the window two.</summary>
    public double TileMilliseconds { get; private set; } = WaitMilliseconds / TerrainTileProtocol.WindowTiles;

    public int Tiles { get; private set; } = TerrainTileProtocol.WindowTiles;

    /// <summary>
    /// A tile has been acknowledged that was sent at <paramref name="sent"/>, when <paramref name="ahead"/> others were on
    /// their way.
    /// </summary>
    public void Received(long sent, int ahead, long now)
    {
        long took = Math.Max(0, now - sent);
        this.quickest = Math.Min(this.quickest, took);
        long tile = Math.Max(0, now - Math.Max(this.lastReceived, sent));
        this.lastReceived = now;
        if (ahead == 0)
            return;

        if (tile < this.TileMilliseconds)
        {
            if (ahead + 1 < this.Tiles)
                return;
        }
        else
        {
            tile = Math.Min(Math.Min(tile, took - this.quickest), (long)WaitMilliseconds);
            if (tile <= this.TileMilliseconds)
                return;
        }

        this.TileMilliseconds += (tile - this.TileMilliseconds) * Weight;
        int carries = (int)Math.Min(WaitMilliseconds / Math.Max(this.TileMilliseconds, 1), TerrainTileProtocol.MostWindowTiles);
        this.Tiles = Math.Clamp(carries, TerrainTileProtocol.WindowTiles, Math.Min(this.Tiles + 1, TerrainTileProtocol.MostWindowTiles));
    }
}
