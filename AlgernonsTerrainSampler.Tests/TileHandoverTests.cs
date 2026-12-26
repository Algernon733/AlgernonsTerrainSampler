using System.IO;
using AlgernonsTerrainSampler.Tiles;
using ProtoBuf;

namespace AlgernonsTerrainSampler.Tests;

/// <summary>Tiles made already, on disk, as they are when a world is visited again: some 41 KiB each, as real ones are.</summary>
public sealed class TilesOnDisk : IDisposable
{
    private readonly TemporaryFolder folder = new();

    public TilesOnDisk()
    {
        using TerrainTileDiskCache disk = this.Open();
        Random random = new(5);
        foreach (TerrainTileKey key in this.Keys)
        {
            TerrainTile tile = new(key);
            random.NextBytes(tile.ClimateR);
            random.NextBytes(tile.ClimateG);
            random.NextBytes(tile.Rainfall.AsSpan(0, 9000));
            disk.Store(key, TerrainTileCodec.Encode(tile));
        }
    }

    public TerrainTileKey[] Keys { get; } = [.. Enumerable.Range(0, 240).Select(i => new TerrainTileKey(4, 1000 + (i % 15), 1000 + (i / 15)))];

    internal TerrainTileDiskCache Open()
    {
        TerrainTileDiskCache disk = new(this.folder.Path, TerrainTileIdentity.Hash(writer => writer.Write("handover")), 64);
        Wait.Until(() => disk.Ready, () => { }, "the disk index");
        return disk;
    }

    public void Dispose() => this.folder.Dispose();
}

/// <summary>
/// How fast tiles reach a client, by a clock of the test's own: the server's ticks 33 ms apart, its listener run by the
/// game's rule, acknowledgements heard after the listener of the tick they arrive in, and the client's frames 17 ms apart.
/// </summary>
public class TileHandoverTests(TilesOnDisk tiles) : IClassFixture<TilesOnDisk>
{
    private const double TickMilliseconds = 1000 / 30.0;
    private const double FrameMilliseconds = 1000 / 60.0;

    /// <summary>A connection: what it carries, in megabits a second, and how long there and back.</summary>
    public sealed record Connection(double Megabits, double RoundTrip)
    {
        public double Milliseconds(int bytes) => bytes * 8 / (this.Megabits * 1000);
    }

    private sealed class Player(string uid, Connection? connection)
    {
        public readonly string Uid = uid;
        public readonly Connection? Connection = connection;
        public readonly List<TerrainTileKey> Had = [];
        public readonly Queue<(double Due, TerrainTileReceived Received)> Acknowledgements = new();
        public double LineFreeAt;
        public double LongestWait;
        public int Unacknowledged;
        public int MostUnacknowledged;
        public double DoneAt;
    }

    private sealed class Simulation : IDisposable
    {
        public readonly List<Player> Players = [];
        public readonly List<int> SentByRun = [];
        public readonly List<string> Log = [];
        public readonly TerrainTileSender Sender;
        public readonly TerrainTileService Service;
        public long BytesSent;
        public long AllocatedByRuns;
        private readonly TerrainTileDiskCache disk;
        private readonly TerrainTileHandover handover;
        private readonly TerrainTileKey anyKey;
        private readonly int interval;
        private readonly double acknowledgeAfter;
        private double time;
        private double lastRun = -1000;

        public Simulation(TilesOnDisk tiles, bool old = false, int transferKilobytes = 256, double acknowledgeAfter = 0)
        {
            this.disk = tiles.Open();
            this.anyKey = tiles.Keys[0];
            this.interval = TerrainTileHandover.Interval(old);
            this.acknowledgeAfter = acknowledgeAfter;
            this.Sender = new TerrainTileSender(this.Send, (_, _) => Assert.Fail("a tile was refused"), (_, _) => { }, this.Log.Add, (uid, key, data) => this.Arrives(this.PlayerOf(uid), key, this.time, data.Length), old);
            this.Service = new TerrainTileService(
                1024000,
                1024000,
                (_, _) => throw new InvalidOperationException("every tile is on disk"),
                this.disk,
                new TerrainTileService.Settings(1, 64, 1024, 4096),
                _ => TerrainTileOwner.Unlimited,
                this.Sender.Enqueue,
                this.Sender.Refuse,
                clock: () => (long)this.time,
                queue: this.Sender);
            this.handover = new TerrainTileHandover(this.Sender, transferKilobytes, old);
        }

        public double Seconds => this.time / 1000;

        private Player PlayerOf(string uid) => this.Players.Single(player => player.Uid == uid);

        /// <summary>A player who wants the tiles, nearest first: in the server's process when there is no connection.</summary>
        public Player Join(string uid, IReadOnlyList<TerrainTileKey> keys, Connection? connection)
        {
            Player player = new(uid, connection);
            this.Players.Add(player);
            this.Sender.Touch(uid);
            if (connection == null)
                this.Sender.UseProcess(uid);

            this.Service.Apply(uid, new TerrainTileWant
            {
                AddStep = [.. keys.Select(k => k.Step)],
                AddX = [.. keys.Select(k => k.TileX)],
                AddZ = [.. keys.Select(k => k.TileZ)],
                AddPriority = [.. keys.Select((_, i) => i)]
            });
            return player;
        }

        private void Send(string uid, TerrainTileData data)
        {
            Player player = this.PlayerOf(uid);
            this.BytesSent += data.Data!.Length;
            if (player.Connection is Connection line)
            {
                player.LineFreeAt = Math.Max(player.LineFreeAt, this.time) + line.Milliseconds(data.Data.Length);
                player.LongestWait = Math.Max(player.LongestWait, player.LineFreeAt - this.time);
            }

            if (data.Offset + data.Data.Length == data.Total)
                this.Arrives(player, new TerrainTileKey(data.Step, data.TileX, data.TileZ), player.Connection == null ? this.time : player.LineFreeAt + (player.Connection.RoundTrip / 2), data.Total);
        }

        // The client acknowledges a tile in the next of its frames, and the server hears after its own next listener.
        private void Arrives(Player player, TerrainTileKey key, double at, int bytes)
        {
            Assert.True(bytes > 30 * 1024, "the tile is smaller than real ones are");
            player.Had.Add(key);
            player.MostUnacknowledged = Math.Max(player.MostUnacknowledged, ++player.Unacknowledged);
            double frame = Math.Ceiling((at + 0.001) / FrameMilliseconds) * FrameMilliseconds;
            player.Acknowledgements.Enqueue((frame + (player.Connection?.RoundTrip / 2 ?? 0) + this.acknowledgeAfter, new TerrainTileReceived { Step = key.Step, TileX = key.TileX, TileZ = key.TileZ }));
        }

        public void Tick()
        {
            this.time += TickMilliseconds;
            if ((long)this.time - this.lastRun > this.interval)
            {
                this.lastRun = (long)this.time;
                long before = this.Sender.TilesSent;
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                this.handover.Run(this.Service, 0, (long)this.time);
                this.AllocatedByRuns += GC.GetAllocatedBytesForCurrentThread() - allocated;
                this.SentByRun.Add((int)(this.Sender.TilesSent - before));
            }

            foreach (Player player in this.Players)
            {
                while (player.Acknowledgements.TryPeek(out (double Due, TerrainTileReceived Received) next) && next.Due <= this.time)
                {
                    _ = player.Acknowledgements.Dequeue();
                    player.Unacknowledged--;
                    this.Sender.OnReceived(player.Uid, next.Received, (long)this.time);
                }

                if (player.DoneAt == 0 && this.Service.WantedBy(player.Uid) == 0 && this.Sender.Sending(player.Uid) == 0)
                    player.DoneAt = this.time;
            }

            // The disk is read in turn on one thread: once this has been, every read started in this tick has.
            using ManualResetEventSlim read = new();
            Assert.True(this.disk.TryRead(this.anyKey, _ => read.Set()));
            read.Wait();
        }

        public void RunUntilDone()
        {
            while (this.Players.Any(player => player.DoneAt == 0))
            {
                Assert.True(this.time < 600_000, "the tiles never all went");
                this.Tick();
            }
        }

        /// <summary>Tiles a second the player had, while there were more to come.</summary>
        public static double Rate(Player player) => player.Had.Count / (player.DoneAt / 1000);

        /// <summary>What the runs sent, but for the first two, before anything can have been read, and the last few.</summary>
        public int[] InFullFlow() => [.. this.SentByRun.Skip(2).Take(Math.Max(0, this.SentByRun.FindLastIndex(sent => sent > 0) - 3))];

        public void Dispose() => this.Service.Dispose();
    }

    [Theory]
    [InlineData(0, 85)]
    [InlineData(33, 70)]
    [InlineData(67, 58)]
    public void In_single_player_every_run_sends_tiles_sixty_a_second_or_more(double acknowledgeAfter, double atLeast)
    {
        using Simulation server = new(tiles, acknowledgeAfter: acknowledgeAfter);
        Player player = server.Join("p", tiles.Keys, null);
        server.RunUntilDone();

        Assert.Equal(tiles.Keys, player.Had); // Each once, the most urgent first.
        Assert.True(Simulation.Rate(player) >= atLeast, $"{Simulation.Rate(player):0.0} a second; sent by run {string.Join(' ', server.SentByRun)}");
        Assert.All(server.SentByRun, sent => Assert.True(sent <= TerrainTileSender.TilesPerTick));
        Assert.True(server.InFullFlow().Average() >= 1.9, $"sent by run {string.Join(' ', server.SentByRun)}");
        if (acknowledgeAfter == 0)
            Assert.DoesNotContain(0, server.InFullFlow());

        Assert.Equal(0, server.BytesSent); // None of it over the channel.
    }

    [Fact]
    public void The_switch_puts_back_two_tiles_every_other_run_fifteen_a_second()
    {
        using Simulation server = new(tiles, old: true);
        Player player = server.Join("p", tiles.Keys, null);
        server.RunUntilDone();

        Assert.Equal(tiles.Keys, player.Had);
        Assert.InRange(Simulation.Rate(player), 14, 16);
        Assert.Equal([0, 2, 0, 2, 0, 2, 0, 2], server.SentByRun.Take(8));
        server.Tick();
        server.Tick();
        Assert.True(server.BytesSent > 0, "single player did not go over the channel");
        Assert.Contains(server.Log, line => line.Contains("240 tiles") && !line.Contains("within this process"));
    }

    [Theory]
    [InlineData(0.5, 40)]
    [InlineData(1, 10)]
    [InlineData(2, 200)]
    [InlineData(5, 20)]
    public void On_a_slow_connection_no_more_than_two_tiles_are_on_their_way_and_the_games_packets_wait_no_longer(double megabits, double roundTrip)
    {
        TerrainTileKey[] keys = tiles.Keys[..60];
        double oldWait, wait, oldRate, rate;
        using (Simulation old = new(tiles, old: true))
        {
            Player player = old.Join("p", keys, new Connection(megabits, roundTrip));
            old.RunUntilDone();
            (oldWait, oldRate) = (player.LongestWait, Simulation.Rate(player));
        }

        using (Simulation server = new(tiles))
        {
            Player player = server.Join("p", keys, new Connection(megabits, roundTrip));
            server.RunUntilDone();
            Assert.Equal(keys, player.Had);
            Assert.Equal(TerrainTileProtocol.WindowTiles, player.MostUnacknowledged);
            (wait, rate) = (player.LongestWait, Simulation.Rate(player));
        }

        Assert.True(wait <= oldWait * 1.05, $"{wait:0} ms against {oldWait:0}");
        Assert.True(rate >= oldRate * 0.99, $"{rate:0.0} a second against {oldRate:0.0}");
    }

    [Theory]
    [InlineData(10, 20, 18)]
    [InlineData(20, 40, 25)]
    [InlineData(50, 20, 45)]
    [InlineData(100, 5, 60)]
    [InlineData(1000, 1, 60)]
    [InlineData(1000, 100, 38)]
    public void On_a_faster_connection_tiles_go_faster_and_the_games_packets_wait_a_tenth_of_a_second_at_most(double megabits, double roundTrip, double atLeast)
    {
        using Simulation server = new(tiles);
        Player player = server.Join("p", tiles.Keys, new Connection(megabits, roundTrip));
        server.RunUntilDone();

        Assert.Equal(tiles.Keys, player.Had);
        Assert.True(Simulation.Rate(player) >= atLeast, $"{Simulation.Rate(player):0.0} a second, {player.MostUnacknowledged} at most on their way; sent by run {string.Join(' ', server.SentByRun)}");
        Assert.InRange(player.MostUnacknowledged, TerrainTileProtocol.WindowTiles, TerrainTileProtocol.MostWindowTiles);

        // A little over, for the tile that shows the window has grown too far.
        Assert.True(player.LongestWait <= TerrainTileWindow.WaitMilliseconds * 1.4, $"{player.LongestWait:0} ms");
    }

    [Fact]
    public void A_slow_player_keeps_its_window_beside_a_fast_one_and_neither_holds_the_other_up()
    {
        using Simulation server = new(tiles);
        Player host = server.Join("host", tiles.Keys, null);
        Player fast = server.Join("fast", tiles.Keys, new Connection(200, 10));
        Player slow = server.Join("slow", tiles.Keys[..40], new Connection(1, 50));
        server.RunUntilDone();

        Assert.True(Simulation.Rate(host) >= 60, $"{Simulation.Rate(host):0.0} a second");
        Assert.True(Simulation.Rate(fast) >= 55, $"{Simulation.Rate(fast):0.0} a second");
        Assert.Equal(TerrainTileProtocol.WindowTiles, slow.MostUnacknowledged);
        Assert.Equal(tiles.Keys[..40], slow.Had);
    }

    [Fact]
    public void The_transfer_budget_is_the_same_bytes_a_second_at_every_tick()
    {
        // 64 KiB in 50 ms is 1.25 MiB a second, about 31 of these tiles, whoever they go to.
        using Simulation server = new(tiles, transferKilobytes: 64);
        _ = server.Join("a", tiles.Keys[..100], new Connection(1000, 1));
        _ = server.Join("b", tiles.Keys[..100], new Connection(1000, 1));
        server.RunUntilDone();

        double kilobytesASecond = server.BytesSent / 1024.0 / server.Seconds;
        Assert.InRange(kilobytesASecond, 64 * 20 * 0.9, (64 * 20) + (64 / server.Seconds));
    }

    [Fact]
    public void In_single_player_a_tile_leaves_the_server_hardly_any_garbage()
    {
        double Garbage(bool old)
        {
            using Simulation server = new(tiles, old);
            _ = server.Join("p", tiles.Keys, null);
            server.RunUntilDone();
            return server.AllocatedByRuns / 1024.0 / tiles.Keys.Length;
        }

        _ = Garbage(old: false); // Compiled, and its lists grown.
        double now = Garbage(old: false), before = Garbage(old: true);
        Assert.True(now < 4, $"{now:0.0} KiB a tile");
        Assert.True(before > 40, $"{before:0.0} KiB a tile before: the fragments' copies");
    }

    [Fact]
    public void A_fill_is_summed_up_in_the_log_once()
    {
        using Simulation server = new(tiles);
        for (int idle = 0; idle < 100; idle++)
            server.Tick();

        Assert.Contains("0.00 ms a tick on the server's main thread, 0.0 at most", server.Sender.RunCost!()); // Nothing in hand yet.
        _ = server.Join("p", tiles.Keys, null);
        _ = server.Join("q", tiles.Keys[..20], null);
        server.RunUntilDone();
        for (int tick = 0; tick < 20; tick++)
            server.Tick();

        string line = Assert.Single(server.Log, text => text.Contains("a second"));
        Assert.Contains("sent client p 240 tiles", line);
        Assert.Contains("within this process, 8 unacknowledged at most", line);
        Assert.Contains("ms a tick on the server's main thread", line);
    }

    [Fact]
    public void A_window_grows_only_as_far_as_it_was_filled_and_comes_down_within_six_tiles()
    {
        TerrainTileWindow window = new();
        long now = 1000;
        for (int i = 0; i < 100; i++)
            window.Received(now, 0, now += 40); // Never more than one on its way: nothing learnt.

        Assert.Equal(TerrainTileProtocol.WindowTiles, window.Tiles);
        for (int i = 0; i < 100; i++)
            window.Received(now - 40, 2, now += 1); // Quick, but only three at once.

        Assert.InRange(window.Tiles, 3, 4);
        for (int i = 0; i < 40; i++)
            window.Received(now - 40, window.Tiles - 1, now += 1);

        Assert.Equal(TerrainTileProtocol.MostWindowTiles, window.Tiles);

        // The connection fills up: each tile now takes 300 ms.
        for (int i = 0; i < 6; i++)
            window.Received(now - 2000, window.Tiles - 1, now += 300);

        Assert.Equal(TerrainTileProtocol.WindowTiles, window.Tiles);
    }

    [Fact]
    public void A_client_that_stands_still_for_a_moment_has_its_window_back_soon()
    {
        TerrainTileWindow window = new();
        long now = 1000;
        for (int i = 0; i < 100; i++)
            window.Received(now - 40, window.Tiles - 1, now += 2);

        Assert.Equal(TerrainTileProtocol.MostWindowTiles, window.Tiles);
        window.Received(now, 7, now += 3000);
        Assert.InRange(window.Tiles, 6, TerrainTileProtocol.MostWindowTiles);
        for (int i = 0; i < 7; i++)
            window.Received(now - 3000, 7, now);

        Assert.Equal(TerrainTileProtocol.MostWindowTiles, window.Tiles);
    }
}

/// <summary>Both halves in one process, and versions of the protocol's messages that differ.</summary>
public class TileInProcessTests
{
    private const string Player = "player-uid";
    private static readonly TerrainTileKey Key = new(4, 1000, 1000);

    // The hello as it was up to 2.0.0-dev.3.
    [ProtoContract]
    public sealed class OldHello
    {
        [ProtoMember(1)] public int Protocol { get; set; } = 1;
    }

    private static TTo Cross<TFrom, TTo>(TFrom message)
    {
        using MemoryStream stream = new();
        Serializer.Serialize(stream, message);
        stream.Position = 0;
        return Serializer.Deserialize<TTo>(stream);
    }

    [Fact]
    public void An_older_client_is_not_taken_to_be_in_the_process_and_an_older_server_reads_a_newer_hello()
    {
        TerrainTileHello fromOld = Cross<OldHello, TerrainTileHello>(new OldHello());
        Assert.Equal(TerrainTileProtocol.Version, fromOld.Protocol);
        Assert.NotEqual(TerrainTileHandover.Process, fromOld.Process);

        OldHello fromNew = Cross<TerrainTileHello, OldHello>(new TerrainTileHello { Process = TerrainTileHandover.Process });
        Assert.Equal(1, fromNew.Protocol);

        Assert.Equal(TerrainTileHandover.Process, Cross<TerrainTileHello, TerrainTileHello>(new TerrainTileHello { Process = TerrainTileHandover.Process }).Process);
    }

    [Fact]
    public void Without_a_way_to_hand_tiles_over_or_with_the_switch_a_client_here_is_served_over_the_channel()
    {
        foreach (bool old in new[] { false, true })
        {
            int pieces = 0, whole = 0;
            TerrainTileSender sender = new((_, _) => pieces++, (_, _) => { }, (_, _) => { }, sendWhole: old ? (_, _, _) => whole++ : null, old: old);
            sender.Touch(Player);
            sender.UseProcess(Player);
            sender.Enqueue(Player, Key, new byte[1000]);
            _ = sender.Tick(1 << 20, 0);
            Assert.Equal((1, 0), (pieces, whole));
            Assert.Equal(TerrainTileProtocol.WindowTiles, sender.Window(Player));
        }
    }

    private static TerrainTileClientCore Client(List<TerrainTileWant> wants, List<TerrainTileReceived> received)
    {
        TerrainTileClientCore core = new(wants.Add, _ => null, sendReceived: received.Add, background: work => work());
        core.OnStatus(new TerrainTileStatus { Available = true, Identity = TerrainTileIdentity.Hash(writer => writer.Write("in process")), MaxWantedTiles = 1024 });
        return core;
    }

    [Fact]
    public void A_tile_handed_over_whole_reaches_its_consumer_and_is_acknowledged_wanted_or_not()
    {
        List<TerrainTileReceived> received = [];
        List<TerrainTile> had = [];
        using TerrainTileClientCore client = Client([], received);
        TerrainTile tile = new(Key);
        tile.Height[5] = 123;
        byte[] data = TerrainTileCodec.Encode(tile);
        byte[] before = [.. data];

        client.OnWhole(Key, data); // Nobody asked for it.
        client.Tick();
        Assert.Equal(0, client.Received);
        Assert.Equal(Key.TileX, Assert.Single(received).TileX);

        _ = client.Requests.Request(Key, 0, had.Add, Assert.Fail);
        client.Tick();
        client.OnWhole(Key, data);
        Assert.Empty(had); // Never inside the call that brought it.
        client.Tick();
        Assert.Equal(123, Assert.Single(had).Height[5]);
        Assert.Equal(2, received.Count);
        Assert.Equal(0, client.OnServer);

        client.OnWhole(Key, data); // A second copy, as after a drop and a new want: acknowledged, and no more.
        client.Tick();
        _ = Assert.Single(had);
        Assert.Equal(3, received.Count);
        Assert.Equal(before, data);
    }

    [Fact]
    public void A_tile_handed_over_as_the_client_goes_is_let_go()
    {
        List<TerrainTileReceived> received = [];
        TerrainTileClientCore client = Client([], received);
        _ = client.Requests.Request(Key, 0, _ => Assert.Fail("a tile after the end"), null);
        client.Tick();
        client.Dispose();
        client.OnWhole(Key, TerrainTileCodec.Encode(new TerrainTile(Key)));
        client.Tick();
        Assert.Empty(received);
    }

    [Fact]
    public void Dropped_on_its_way_and_asked_for_again_it_is_handed_over_again()
    {
        List<TerrainTileKey> whole = [];
        TerrainTileSender sender = new((_, _) => Assert.Fail("over the channel"), (_, _) => { }, (_, _) => { }, sendWhole: (_, key, _) => whole.Add(key));
        sender.UseProcess(Player);
        using TerrainTileService service = new(1024000, 1024000, new FakeTerrain().Sample, null, new TerrainTileService.Settings(1, 64, 1024, 4096), _ => TerrainTileOwner.Unlimited, sender.Enqueue, sender.Refuse, queue: sender);
        TerrainTileHandover handover = new(sender, 256);
        long now = 0;
        service.Want(Player, Key, 0);
        Wait.Until(() => whole.Count == 1, () => handover.Run(service, 0, now += 33), "the tile");

        service.Want(Player, Key, 0); // Still on its way: no more than a change of priority.
        handover.Run(service, 0, now += 33);
        _ = Assert.Single(whole);

        service.Drop(Player, Key);
        service.Want(Player, Key, 0);
        handover.Run(service, 0, now += 33);
        Assert.Equal([Key, Key], whole);
    }

    [Fact]
    public void A_client_that_leaves_in_the_middle_of_a_run_does_not_stop_the_others()
    {
        // The game drops a player at once when a send to it fails, which reaches the sender inside its own tick.
        List<string> sent = [];
        TerrainTileSender sender = null!;
        sender = new TerrainTileSender(
            (uid, _) =>
            {
                sent.Add(uid);
                if (uid == "b")
                    sender.Remove("b");
            },
            (_, _) => { },
            (_, _) => { });
        foreach (string uid in new[] { "a", "b", "c" })
        {
            sender.Enqueue(uid, Key, new byte[1000]);
            sender.Enqueue(uid, new TerrainTileKey(4, 1, 1), new byte[1000]);
        }

        _ = sender.Tick(1 << 20, 0);
        Assert.Equal(2, sent.Count(uid => uid == "a"));
        Assert.Equal(1, sent.Count(uid => uid == "b"));
        Assert.Equal(2, sent.Count(uid => uid == "c"));
        Assert.Equal(2, sender.Clients);
    }
}
