#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AlgernonsTerrainSampler.Tiles;

/// <summary>
/// The server's end of the channel, per client: tiles in fragments of at most <see cref="TerrainTileProtocol.FragmentBytes"/>,
/// and refusals, under a byte budget per tick shared by every client, round robin so that one client's burst cannot
/// starve the rest. A client gets one tile finished before the next is started, no more than
/// <see cref="TilesPerTick"/> in one tick, and no more than its window (<see cref="TerrainTileWindow"/>) that it has not yet
/// said it received. The client in the server's own process, as in single player, gets its tiles whole, as they are in the
/// service's memory, without the channel (<see cref="UseProcess"/>).
/// </summary>
/// <remarks>
/// <para>The window is there because the game's send does not wait: it hands each packet to the socket and has no queue
/// limit, so without it a slow client's backlog would sit in server memory with its gameplay packets behind it. It binds
/// a client that acknowledges honestly. One that acknowledges tiles it has not read can still have the game buffer
/// sends to it at up to the byte budget's rate, and the game's <c>SendAsync</c> offers neither a limit nor a way to see
/// how much is buffered; the budget per tick, shared by every client, is what bounds that.</para>
/// <para>The channel costs six copies of a tile, between the fragments, the messages and the packets of both ends. In one
/// process that is garbage the player's own game has to collect, some 250 KiB a tile, for bytes that both ends can read
/// where they are.</para>
/// <para>The game's channel compresses every packet over 1,460 bytes with Zstandard while the server's
/// <c>CompressPackets</c> is on, as it is by default, and <c>IServerNetworkChannel</c> has no way to send one without.
/// Tiles are Brotli already, so that is some CPU for nothing; Zstandard passes data it cannot compress quickly, and
/// fragments small enough to escape it would cost more in packets than it does.</para>
/// <para>A client's queue holds each tile once, and no more than its window: the service hands a client a
/// tile only while there is room (<see cref="Room"/>), and keeps the rest wanted, within its own memory budget, until
/// there is. So the sender holds the bytes of three tiles at most for a slow client, the queued ones and the one being
/// sent, and of nine for any, whatever the client does; tiles sent and not yet acknowledged it holds by key alone. A tile
/// leaves the queue when the client stops wanting it before it has started, and the service counts the queue against the
/// client's <see cref="TerrainTileService.Settings.MaxWantedTiles"/>.</para>
/// <para>Refusals wait for the client's turn too, gathered by reason, so one message answers thousands of tiles. A
/// client never has more than <see cref="MaxQueuedRefusals"/> waiting: a well behaved one cannot, since each tile it adds
/// is answered once and it adds no more than the limit, so past that the rest are dropped.</para>
/// <para>Main thread only.</para>
/// </remarks>
internal sealed class TerrainTileSender : ITerrainTileQueue
{
    public const int MaxQueuedRefusals = 65536;

    /// <summary>
    /// Most tiles one client is started on in a tick: 90 a second at the server's usual thirty ticks. With the byte budget,
    /// it keeps the tick after a long one short, and few the tiles that reach the client's main thread in one frame.
    /// </summary>
    public const int TilesPerTick = 3;

    /// <summary>A client's tiles are summed up in the log once none of them waits any more, if they were as many as this.</summary>
    private const int TilesToTell = 200;

    private const int ProgressMilliseconds = 5000;

    private readonly bool old;
    private readonly Action<string, TerrainTileData> sendData;
    private readonly Action<string, TerrainTileRefused> sendRefused;
    private readonly Action<string, TerrainTileProgress> sendProgress;
    private readonly Action<string, TerrainTileKey, byte[]>? sendWhole;
    private readonly Action<string>? log;
    private readonly Dictionary<string, Client> clients = new(StringComparer.Ordinal);
    private readonly List<string> order = [];
    private int cursor;

    public TerrainTileSender(
        Action<string, TerrainTileData> sendData,
        Action<string, TerrainTileRefused> sendRefused,
        Action<string, TerrainTileProgress> sendProgress,
        Action<string>? log = null,
        Action<string, TerrainTileKey, byte[]>? sendWhole = null,
        bool old = false)
    {
        this.sendData = sendData;
        this.sendRefused = sendRefused;
        this.sendProgress = sendProgress;
        this.sendWhole = sendWhole;
        this.log = log;
        this.old = old;
    }

    public long BytesSent { get; private set; }

    public long TilesSent { get; private set; }

    public long TilesRefused { get; private set; }

    public long RefusalsSent { get; private set; }

    public int Clients => this.clients.Count;

    /// <summary>What the ticks have cost, for the line in the log when a client has had many tiles.</summary>
    public Func<string>? RunCost { get; set; }

    /// <summary>
    /// Ticks in which a client that wants tiles, and could have been sent one, had none ready: what it waited on was the
    /// tiles, their reading or their making, not its connection.
    /// </summary>
    public long TicksWithoutATile { get; private set; }

    /// <summary>How many tiles the client may have unacknowledged now.</summary>
    public int Window(string uid) => this.clients.TryGetValue(uid, out Client? client) ? this.WindowOf(client) : 0;

    /// <summary>
    /// The client is in this process, so its tiles go to it whole and without the channel, and nothing of the game's waits
    /// behind them.
    /// </summary>
    public void UseProcess(string uid)
    {
        if (this.sendWhole != null && !this.old)
            this.ClientFor(uid).InProcess = true;
    }

    private int WindowOf(Client client)
        => this.old ? TerrainTileProtocol.WindowTiles
            : client.InProcess ? TerrainTileProtocol.MostWindowTiles
            : client.Window.Tiles;

    /// <summary>Refused tiles waiting to be told to the client.</summary>
    public int RefusalsQueued(string uid) => this.clients.TryGetValue(uid, out Client? client) ? client.RefusalCount : 0;

    /// <summary>Tiles on their way to the client: queued, being sent, and sent but not yet acknowledged.</summary>
    public int Sending(string uid)
        => this.clients.TryGetValue(uid, out Client? client) ? client.Queue.Count + (client.Current != null ? 1 : 0) + client.Unacknowledged.Count : 0;

    /// <summary>
    /// The client has the whole tile: the window has room for another, and may change. Keys it was not sent are ignored.
    /// </summary>
    public void OnReceived(string uid, TerrainTileReceived received, long now)
    {
        TerrainTileKey key = new(received.Step, received.TileX, received.TileZ);
        if (!this.clients.TryGetValue(uid, out Client? client))
            return;

        int at = client.IndexOf(key);
        if (at < 0)
            return;

        Sent sent = client.Unacknowledged[at];
        client.Unacknowledged.RemoveAt(at);
        client.Window.Received(sent.At, sent.Ahead, now);
        if (client.Current?.Key != key && client.IndexOf(key) < 0)
            _ = client.DroppedInFlight.Remove(key);
    }

    /// <summary>Queues a tile for the client, unless it is queued already.</summary>
    public void Enqueue(string uid, TerrainTileKey key, byte[] data)
    {
        Client client = this.ClientFor(uid);
        if (!client.Queued.ContainsKey(key))
            client.Queued[key] = client.Queue.AddLast((key, data));
    }

    /// <summary>Tells the client, in its turn, that it will not get the tile. Refusing a tile twice for one reason tells it once.</summary>
    public void Refuse(string uid, TerrainTileKey key, string reason)
    {
        Client client = this.ClientFor(uid);
        if (client.RefusalCount >= MaxQueuedRefusals)
        {
            if (!client.RefusalsDropped)
                this.log?.Invoke($"client {uid} has {MaxQueuedRefusals} refused tiles waiting to be told; dropping the rest.");

            client.RefusalsDropped = true;
            return;
        }

        if (!client.RefusalsByReason.TryGetValue(reason, out Refusals? refusals))
        {
            refusals = new Refusals(reason);
            client.RefusalsByReason[reason] = refusals;
            client.Refusals.Enqueue(refusals);
        }

        if (refusals.Set.Add(key))
        {
            refusals.Keys.Add(key);
            client.RefusalCount++;
        }
    }

    /// <summary>A client's want message: to the service, or, while there is none, every tile it adds refused, in one answer.</summary>
    public void OnWant(string uid, TerrainTileWant want, TerrainTileService? service, string unavailableReason)
    {
        this.Touch(uid);
        if (service != null)
        {
            service.Apply(uid, want);
            return;
        }

        foreach ((TerrainTileKey key, _) in want.Adds())
            this.Refuse(uid, key, unavailableReason);
    }

    /// <summary>
    /// A client that says hello or wants tiles is known from then, so it hears how its tiles are getting on every five
    /// seconds while any wait, from five seconds after they started to, whether or not one is yet on its way.
    /// </summary>
    public void Touch(string uid) => _ = this.ClientFor(uid);

    public void Remove(string uid)
    {
        if (this.clients.Remove(uid))
            _ = this.order.Remove(uid);
    }

    /// <summary>Tiles queued for the client that have not started on their way.</summary>
    public int Count(string owner) => this.clients.TryGetValue(owner, out Client? client) ? client.Queue.Count : 0;

    /// <summary>How many more tiles the client can be handed now; unlimited for an owner that is not a client here.</summary>
    public int Room(string owner) => this.clients.TryGetValue(owner, out Client? client) ? Math.Max(0, this.WindowOf(client) - client.Queue.Count) : int.MaxValue;

    /// <summary>The bytes of tiles the sender holds for the client: those queued and the one being sent.</summary>
    public long BytesHeld(string uid)
        => this.clients.TryGetValue(uid, out Client? client) ? client.Queue.Sum(item => (long)item.Data.Length) + (client.Current?.Data.Length ?? 0) : 0;

    public bool OnItsWay(string owner, TerrainTileKey key)
    {
        if (!this.clients.TryGetValue(owner, out Client? client))
            return false;

        if (client.Queued.ContainsKey(key))
            return true;

        bool inFlight = client.Current?.Key == key || client.IndexOf(key) >= 0;
        return inFlight && !client.DroppedInFlight.Contains(key);
    }

    public IReadOnlyList<TerrainTileKey> Keys(string owner)
        => this.clients.TryGetValue(owner, out Client? client) ? [.. client.Queue.Select(item => item.Key)] : [];

    /// <summary>
    /// Takes a tile that has not started on its way out of the client's queue. One already started is finished, but is
    /// marked: the client may have let its first pieces go, so if it asks again, the tile is sent again.
    /// </summary>
    public bool Withdraw(string owner, TerrainTileKey key)
    {
        if (!this.clients.TryGetValue(owner, out Client? client))
            return false;

        if (client.Current?.Key == key || client.IndexOf(key) >= 0)
            _ = client.DroppedInFlight.Add(key);

        if (!client.Queued.Remove(key, out LinkedListNode<(TerrainTileKey Key, byte[] Data)>? node))
            return false;

        client.Queue.Remove(node);
        return true;
    }

    public void WithdrawAll(string owner)
    {
        if (!this.clients.TryGetValue(owner, out Client? client))
            return;

        client.Queue.Clear();
        client.Queued.Clear();
        client.DroppedInFlight.UnionWith(client.Unacknowledged.Select(sent => sent.Key));
        if (client.Current != null)
            _ = client.DroppedInFlight.Add(client.Current.Value.Key);
    }

    /// <summary>
    /// Sends up to <paramref name="budgetBytes"/> of refusals and tile data, a message at a time to each client in turn,
    /// refusals first, and any progress reports that are due. Tiles handed over within the process are not data sent.
    /// </summary>
    /// <param name="service">What the clients' tiles come from, for what they still wait for; null when there is none.</param>
    /// <returns>The bytes sent, by up to one message more than the budget.</returns>
    public int Tick(int budgetBytes, long now, TerrainTileService? service = null)
    {
        for (int i = 0; i < this.order.Count; i++)
        {
            Client client = this.clients[this.order[i]];
            client.StartedThisTick = 0;
            client.NoneReadyThisTick = false;
        }

        int sent = 0;
        int idle = 0;
        while (this.order.Count > 0 && idle < this.order.Count && sent < budgetBytes)
        {
            this.cursor %= this.order.Count;
            Client client = this.clients[this.order[this.cursor]];
            this.cursor++;
            if (client.Refusals.Count > 0)
            {
                idle = 0;
                sent += this.SendRefusals(client);
                continue;
            }

            if (client.Current == null && !this.StartNext(client, now, service))
            {
                idle++;
                continue;
            }

            idle = 0;
            sent += client.InProcess ? this.HandWhole(client, now) : this.SendPiece(client, now);
        }

        // By index, not over a copy made every tick: a send that fails can take a client out of the order.
        for (int i = 0; i < this.order.Count; i++)
        {
            Client client = this.clients[this.order[i]];
            int left = service?.WantedBy(client.Uid) ?? 0;
            int sending = this.Sending(client.Uid);
            if (left == 0 && sending == 0)
                this.TellAndForget(client);

            if ((left == 0 && sending == 0) || client.LastProgress == long.MinValue)
            {
                client.LastProgress = now; // Nothing waiting, or newly known: the next report is five seconds after this.
            }
            else if (now - client.LastProgress >= ProgressMilliseconds)
            {
                client.LastProgress = now;
                this.sendProgress(client.Uid, new TerrainTileProgress { Wanted = left, Sending = sending, Making = service?.Running ?? 0, Waiting = service?.Waiting ?? 0 });
            }
        }

        return sent;
    }

    // Takes the client's next tile from its queue, if the window and the tick have room for one and one is there.
    private bool StartNext(Client client, long now, TerrainTileService? service)
    {
        if (client.Unacknowledged.Count >= this.WindowOf(client) || (client.StartedThisTick >= TilesPerTick && !this.old))
            return false;

        if (client.Queue.First is not LinkedListNode<(TerrainTileKey Key, byte[] Data)> next)
        {
            if (client.StartedThisTick == 0 && !client.NoneReadyThisTick && service?.WantedBy(client.Uid) > 0)
            {
                client.NoneReadyThisTick = true;
                this.TicksWithoutATile++;
                client.TicksWithoutATile++;
            }

            return false;
        }

        client.Queue.RemoveFirst();
        _ = client.Queued.Remove(next.Value.Key);
        _ = client.DroppedInFlight.Remove(next.Value.Key); // This copy was asked for since any copy was dropped.
        client.Current = next.Value;
        client.Offset = 0;
        client.StartedThisTick++;
        if (client.Tiles == 0)
            client.Since = now;

        return true;
    }

    private int SendPiece(Client client, long now)
    {
        (TerrainTileKey key, byte[] data) = client.Current!.Value;
        int count = Math.Min(TerrainTileProtocol.FragmentBytes, data.Length - client.Offset);
        TerrainTileData piece = new()
        {
            Step = key.Step,
            TileX = key.TileX,
            TileZ = key.TileZ,
            Total = data.Length,
            Offset = client.Offset,
            Data = count == data.Length ? data : data.AsSpan(client.Offset, count).ToArray()
        };

        client.Offset += count;
        if (client.Offset >= data.Length)
            this.SentWhole(client, now);

        this.BytesSent += count;
        this.sendData(client.Uid, piece);
        return count;
    }

    private int HandWhole(Client client, long now)
    {
        (TerrainTileKey key, byte[] data) = client.Current!.Value;
        this.SentWhole(client, now);
        this.BytesSent += data.Length;
        this.sendWhole!(client.Uid, key, data);
        return 0;
    }

    private void SentWhole(Client client, long now)
    {
        (TerrainTileKey key, byte[] data) = client.Current!.Value;
        client.Current = null;
        client.Offset = 0;
        client.Unacknowledged.Add(new Sent(key, now, client.Unacknowledged.Count));
        client.Tiles++;
        client.Bytes += data.Length;
        client.LastSent = now;
        this.TilesSent++;
    }

    // Once a client has all it wanted: how fast it had them, if they were many, and what held them up.
    private void TellAndForget(Client client)
    {
        if (client.Tiles >= TilesToTell)
        {
            double seconds = Math.Max(client.LastSent - client.Since, 1) / 1000.0;
            this.log?.Invoke(string.Create(
                CultureInfo.InvariantCulture,
                $"sent client {client.Uid} {client.Tiles} tiles, {client.Bytes / (1024.0 * 1024.0):0.0} MiB, in {seconds:0.0} s: {client.Tiles / seconds:0.0} a second{(client.InProcess ? ", within this process" : "")}, {this.WindowOf(client)} unacknowledged at most; in {client.TicksWithoutATile} tick(s) none was ready{(this.RunCost == null ? "" : $"; {this.RunCost()}")}."));
        }

        client.Tiles = 0;
        client.Bytes = 0;
        client.TicksWithoutATile = 0;
    }

    // One message: up to MaxKeysPerWant of the oldest reason's keys. Returns about what it costs on the wire.
    private int SendRefusals(Client client)
    {
        Refusals refusals = client.Refusals.Peek();
        int count = Math.Min(refusals.Keys.Count, TerrainTileProtocol.MaxKeysPerWant);
        List<TerrainTileKey> keys = refusals.Keys.GetRange(0, count);
        refusals.Keys.RemoveRange(0, count);
        client.RefusalCount -= count;
        if (refusals.Keys.Count == 0)
        {
            _ = client.Refusals.Dequeue();
            _ = client.RefusalsByReason.Remove(refusals.Reason);
        }
        else
        {
            refusals.Set.ExceptWith(keys);
        }

        if (client.RefusalCount == 0)
            client.RefusalsDropped = false;

        this.sendRefused(client.Uid, TerrainTileRefused.For(keys, refusals.Reason));
        this.TilesRefused += count;
        this.RefusalsSent++;
        return 16 + (refusals.Reason.Length * 3) + (count * 12);
    }

    private Client ClientFor(string uid)
    {
        if (!this.clients.TryGetValue(uid, out Client? client))
        {
            client = new Client(uid);
            this.clients[uid] = client;
            this.order.Add(uid);
        }

        return client;
    }

    private sealed class Client
    {
        public readonly string Uid;

        /// <summary>Tiles not yet started, oldest first, and the same by key.</summary>
        public readonly LinkedList<(TerrainTileKey Key, byte[] Data)> Queue = new();
        public readonly Dictionary<TerrainTileKey, LinkedListNode<(TerrainTileKey Key, byte[] Data)>> Queued = [];
        public (TerrainTileKey Key, byte[] Data)? Current;
        public int Offset;

        /// <summary>Sent whole, not yet acknowledged, oldest first. A key may be here twice if it was asked for again.</summary>
        public readonly List<Sent> Unacknowledged = [];

        /// <summary>How many of those there may be, for a client that is not <see cref="InProcess"/>.</summary>
        public readonly TerrainTileWindow Window = new();

        /// <summary>In the server's own process, so tiles go to it whole, without the channel.</summary>
        public bool InProcess;

        /// <summary>Tiles started this tick, and whether one could have been but none was there.</summary>
        public int StartedThisTick;
        public bool NoneReadyThisTick;

        /// <summary>
        /// Since the client last had nothing to wait for: when its first tile was started and its last sent, how many, and
        /// the ticks with none ready.
        /// </summary>
        public long Since;
        public long LastSent;
        public int Tiles;
        public long Bytes;
        public int TicksWithoutATile;

        /// <summary>Tiles being sent or awaiting acknowledgement that the client dropped since they were handed over.</summary>
        public readonly HashSet<TerrainTileKey> DroppedInFlight = [];
        public long LastProgress = long.MinValue;

        /// <summary>Refusals not yet told, by reason, oldest reason first.</summary>
        public readonly Queue<Refusals> Refusals = new();
        public readonly Dictionary<string, Refusals> RefusalsByReason = new(StringComparer.Ordinal);
        public int RefusalCount;
        public bool RefusalsDropped;

        public Client(string uid) => this.Uid = uid;

        /// <summary>Where the oldest unacknowledged copy of the tile is, or -1.</summary>
        public int IndexOf(TerrainTileKey key)
        {
            for (int i = 0; i < this.Unacknowledged.Count; i++)
            {
                if (this.Unacknowledged[i].Key == key)
                    return i;
            }

            return -1;
        }
    }

    /// <summary>A tile sent whole: when, and with how many sent before it still unacknowledged.</summary>
    private readonly record struct Sent(TerrainTileKey Key, long At, int Ahead);

    private sealed class Refusals
    {
        public readonly string Reason;
        public readonly List<TerrainTileKey> Keys = [];
        public readonly HashSet<TerrainTileKey> Set = [];

        public Refusals(string reason) => this.Reason = reason;
    }
}
