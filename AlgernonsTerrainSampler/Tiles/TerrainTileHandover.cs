#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;

namespace AlgernonsTerrainSampler.Tiles;

/// <summary>
/// One run of the server's listener: what has been read and made is handed to the sender, the sender sends, and only then
/// are reads started and tiles made for the room it has left, so that they are there for the next run.
/// </summary>
/// <remarks>
/// <para>Up to 2.0.0-dev.3 the reads were started before the sending, when there was never room for them: each run either
/// sent two tiles or read two, on every second tick of the server, which came to 15 tiles a second.</para>
/// <para><c>VS_RTX_TILE_HANDOVER=0</c> in the environment, read once, puts that back whole, on whichever side it is set:
/// the order, the listeners' interval, two tiles unacknowledged for every client, and single player over the channel. It is
/// there so that one build can be measured both ways.</para>
/// <para>Main thread only.</para>
/// </remarks>
internal sealed class TerrainTileHandover
{
    public const string Switch = "VS_RTX_TILE_HANDOVER";

    // The game runs a listener on the first of its ticks more than its interval after the last: at 20 on every tick of a
    // server at its usual 33 ms, at 50 on every second one.
    private const int ListenerMilliseconds = 20;
    private const int OldListenerMilliseconds = 50;

    // What TransferKilobytesPerTick is counted over, whatever the listener's interval.
    private const int TransferMilliseconds = 50;

    private readonly TerrainTileSender sender;
    private readonly long transferBytes;
    private readonly bool old;
    private long lastRun = long.MinValue;
    private long allowance;
    private long runs;
    private long runTicks;
    private long longestTicks;

    public TerrainTileHandover(TerrainTileSender sender, int transferKilobytesPerTick, bool old = false)
    {
        this.sender = sender;
        this.transferBytes = transferKilobytesPerTick * 1024L;
        this.allowance = this.transferBytes;
        this.old = old;
        this.sender.RunCost = this.TakeCost;
    }

    /// <summary>Whether tiles are handed over as they were up to 2.0.0-dev.3.</summary>
    public static bool Old { get; } = Environment.GetEnvironmentVariable(Switch) == "0";

    /// <summary>How often the listeners on both sides ask to run.</summary>
    public static int Interval(bool old) => old ? OldListenerMilliseconds : ListenerMilliseconds;

    /// <summary>
    /// This process and this copy of the mod, by a name made up as it was loaded: what a client's
    /// <see cref="TerrainTileHello.Process"/> is compared with.
    /// </summary>
    public static string Process { get; } = Guid.NewGuid().ToString("N");

    /// <summary>A clock for the listeners and the acknowledgements, finer than the system's 16 ms.</summary>
    public static long Now => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;

    /// <param name="service">The service, or null while there is none: what the sender refused still has to go out.</param>
    /// <param name="follow">Called once the service knows whether its sampler works, before anything is sent.</param>
    public void Run(TerrainTileService? service, double processCpuPercent, long now, Action<TerrainTileService>? follow = null)
    {
        long start = Stopwatch.GetTimestamp();
        long inHand = this.sender.TilesSent + this.sender.TicksWithoutATile;
        long interval = this.lastRun == long.MinValue ? 0 : now - this.lastRun;
        this.lastRun = now;
        service?.UpdateLoad(processCpuPercent, interval);
        if (this.old)
        {
            service?.Tick();
            if (service != null)
                follow?.Invoke(service);

            _ = this.sender.Tick((int)this.transferBytes, now, service);
        }
        else
        {
            service?.Collect();
            if (service != null)
                follow?.Invoke(service);

            // As many bytes a second as before whatever the interval, and no more in one run than were allowed in one before.
            // A run may end with a message over its allowance, which the next goes without.
            this.allowance = Math.Min(this.allowance + (this.transferBytes * interval / TransferMilliseconds), this.transferBytes);
            this.allowance -= this.sender.Tick((int)this.allowance, now, service);
            service?.Plan();
        }

        // Only a run with tiles in hand counts towards what they cost, or a server's idle hours would hide it.
        if (this.sender.TilesSent + this.sender.TicksWithoutATile == inHand)
            return;

        long took = Stopwatch.GetTimestamp() - start;
        this.runs++;
        this.runTicks += took;
        this.longestTicks = Math.Max(this.longestTicks, took);
    }

    // What the runs with tiles in hand have cost the server's main thread since this was last asked.
    private string TakeCost()
    {
        double perMillisecond = Stopwatch.Frequency / 1000.0;
        string cost = string.Create(
            CultureInfo.InvariantCulture,
            $"{this.runTicks / perMillisecond / Math.Max(this.runs, 1):0.00} ms a tick on the server's main thread, {this.longestTicks / perMillisecond:0.0} at most");
        this.runs = 0;
        this.runTicks = 0;
        this.longestTicks = 0;
        return cost;
    }
}
