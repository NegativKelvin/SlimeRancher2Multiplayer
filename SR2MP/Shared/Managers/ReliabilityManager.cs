using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using SR2MP.Packets.Utils;
using SR2MP.Shared.Utils;

namespace SR2MP.Shared.Managers;

internal sealed class ReliabilityManager
{
    private sealed class PendingPacket : IRecyclable
    {
        public SplitResult SplitData;
        public IPEndPoint Destination = null!;
        public ushort PacketId;
        public byte PacketType;
        public DateTime FirstSendTime;
        public DateTime LastSendTime;
        public int SendCount;

        public bool IsRecycled { get; set; }

        private void Initialize(SplitResult splitData, IPEndPoint destination, ushort packetId,
            byte packetType)
        {
            SplitData = splitData;
            Destination = destination;
            PacketId = packetId;
            PacketType = packetType;

            FirstSendTime = DateTime.UtcNow;
            LastSendTime = DateTime.UtcNow;
            SendCount = 1;
        }

        public void Recycle()
        {
            SplitData.Dispose();
            Destination = null!;
        }

        public void Dispose() => Return(this);

        public static PendingPacket Borrow(SplitResult splitData, IPEndPoint destination,
            ushort packetId, byte packetType)
        {
            var packet = RecyclePool<PendingPacket>.Borrow();
            packet.Initialize(splitData, destination, packetId, packetType);
            return packet;
        }

        public static void Return(PendingPacket packet) => RecyclePool<PendingPacket>.Return(packet);
    }

    private readonly ConcurrentDictionary<PacketKey, PendingPacket> pendingPackets = new();
    private readonly Dictionary<ChannelKey, OrderedStream> streams = new();
    private readonly ConcurrentDictionary<ChannelKey, int> sequenceNumbersByChannel = new();
    private readonly ConcurrentQueue<PendingPacket> pendingDisposal = new();

    private readonly Action<ArraySegment<byte>, IPEndPoint> sendRawCallback;

    private Thread? resendThread;
    private volatile bool isRunning;

    private static readonly TimeSpan ResendInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MaxRetryTime = TimeSpan.FromSeconds(10);
    private const int MaxResendAttempts = 64;

    public ReliabilityManager(Action<ArraySegment<byte>, IPEndPoint> sendRawCallback)
    {
        this.sendRawCallback = sendRawCallback;
    }

    public void Start()
    {
        if (isRunning)
            return;

        isRunning = true;
        resendThread = new Thread(new Action(ResendLoop))
        {
            IsBackground = true,
            Name = "ReliabilityResendThread"
        };
        resendThread.Start();

        SrLogger.LogMessage("ReliabilityManager started");
    }

    public void Stop()
    {
        if (!isRunning)
            return;

        isRunning = false;
        // The resend worker reads pooled chunks. Let it finish before recycling.
        if (resendThread != Thread.CurrentThread)
            resendThread?.Join();
        resendThread = null;

        foreach (var packet in pendingPackets.Values)
            PendingPacket.Return(packet);

        pendingPackets.Clear();
        
        while (pendingDisposal.TryDequeue(out var leftover))
            PendingPacket.Return(leftover);

        lock (streams)
        {
            foreach (var stream in streams.Values) stream.Clear();
            streams.Clear();
        }
        sequenceNumbersByChannel.Clear();

        SrLogger.LogMessage("ReliabilityManager stopped");
    }

    public void TrackPacket(SplitResult splitData, IPEndPoint destination, ushort packetId,
        byte packetType, PacketReliability reliability)
    {
        if (!reliability.HasFlag(PacketReliability.Reliable))
            return;

        var key = new PacketKey(packetType, packetId, destination);
        pendingPackets[key] = PendingPacket.Borrow(splitData, destination, packetId, packetType);
    }

    public void HandleAck(IPEndPoint sender, ushort packetId, byte packetType)
    {
        var key = new PacketKey(packetType, packetId, sender);

        if (!pendingPackets.TryRemove(key, out var packet))
            return;

        SrLogger.LogPacketSize(
            $"ACK received for packet {packetId} (type={packetType}) " +
            $"after {packet.SendCount} sends, " +
            $"latency={(DateTime.UtcNow - packet.FirstSendTime).TotalMilliseconds:F1}ms");
        
        pendingDisposal.Enqueue(packet);
    }

    /// <summary>
    /// Returns the next sequence number for a given packet type / channel / destination.
    /// Sequence numbers wrap from <see cref="ushort.MaxValue"/> back to 1.
    /// </summary>
    public ushort GetNextSequenceNumber(NetworkChannel channel, byte packetType, IPEndPoint destination)
    {
        var key = new ChannelKey(destination, channel, packetType);
        var seq = sequenceNumbersByChannel.AddOrUpdate(
            key,
            1,
            (_, current) => current >= ushort.MaxValue ? 1 : current + 1);

        return (ushort)seq;
    }

    public bool ReceiveOrdered(IPEndPoint sender, ushort sequence, byte type, NetworkChannel channel,
        PacketReliability reliability, Action deliver, Action release)
    {
        var key = new ChannelKey(sender, channel, type);
        lock (streams)
        {
            if (!isRunning)
            {
                release();
                return false;
            }

            if (!streams.TryGetValue(key, out var stream))
            {
                stream = new OrderedStream();
                streams.Add(key, stream);
            }
            return stream.Receive(sequence, reliability == PacketReliability.ReliableOrdered, deliver, release);
        }
    }

    internal void ForgetPeer(IPEndPoint peer)
    {
        lock (streams)
        {
            foreach (var key in streams.Keys.Where(k => k.Matches(peer)).ToArray())
            {
                streams[key].Clear();
                streams.Remove(key);
            }
        }
        foreach (var key in sequenceNumbersByChannel.Keys)
            if (key.Matches(peer)) sequenceNumbersByChannel.TryRemove(key, out _);
    }

    private void ResendLoop()
    {
        while (isRunning)
        {
            try
            {
                var count = pendingPackets.Count;
                if (count == 0)
                {
                    DrainDisposalQueue();
                    Thread.Sleep(10);
                    continue;
                }

                var now           = DateTime.UtcNow;
                var keysToRemove  = ArrayPool<PacketKey>.Shared.Rent(count);
                var removeCount   = 0;

                foreach (var (key, packet) in pendingPackets)
                {
                    if (packet.IsRecycled)
                        continue;
                    
                    if (now - packet.FirstSendTime > MaxRetryTime || packet.SendCount >= MaxResendAttempts)
                    {
                        SrLogger.LogPacketAcknowledge(
                            $"Packet {packet.PacketId} (type={packet.PacketType}) " +
                            $"failed after {packet.SendCount} attempts");
                        keysToRemove[removeCount++] = key;
                        continue;
                    }

                    // Checks if packet should be resent
                    if (now - packet.LastSendTime > ResendInterval)
                    {
                        for (var i = 0; i < packet.SplitData.Count; i++)
                            sendRawCallback(packet.SplitData.Chunks[i], packet.Destination);

                        packet.LastSendTime = now;
                        packet.SendCount++;

                        if (packet.SendCount % 10 == 0)
                        {
                            SrLogger.LogPacketAcknowledge(
                                $"Resending packet {packet.PacketId} " +
                                $"(type={packet.PacketType}) attempt #{packet.SendCount}");
                        }
                    }
                }

                // Remove timed out packets
                for (var i = 0; i < removeCount; i++)
                {
                    if (pendingPackets.TryRemove(keysToRemove[i], out var timedOutPacket))
                        PendingPacket.Return(timedOutPacket);
                }

                ArrayPool<PacketKey>.Shared.Return(keysToRemove);

                DrainDisposalQueue();

                Thread.Sleep(10);
            }
            catch (Exception ex)
            {
                SrLogger.LogError($"ResendLoop error: {ex}");
            }
        }
    }
    
    private void DrainDisposalQueue()
    {
        while (pendingDisposal.TryDequeue(out var packet))
            PendingPacket.Return(packet);
    }

    public int GetPendingPacketCount() => pendingPackets.Count;
}