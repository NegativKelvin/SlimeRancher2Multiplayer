using System.Buffers.Binary;

namespace SR2MP.Shared.Utils;

// Stock 0.3.9 compares sequence numbers by (endpoint, channel, type).
// Netcode.1 and .2 compare all actor sequences together. Keep ONE counter
// per recipient, but spread actors across channel bytes for stock receivers.
internal sealed class HostMotionChannels
{
    // Other ordered types use the existing counter per (peer, type, channel).
    // Keep the public channels 0-13 available to the original protocol.
    internal static byte ForId(long id) => (byte)(16 + ((ulong)id % 112));

    internal static byte ForPlayer(string? playerId)
    {
        if (string.IsNullOrEmpty(playerId)) return ForId(0);
        uint id = 0;
        foreach (var c in playerId) id = unchecked(id * 31 + c);
        return ForId(id);
    }

    private const int LaneCount = 128;
    private const int Period = ushort.MaxValue; // the wire skips zero
    private readonly long[] lastSend = new long[LaneCount];
    private readonly long[] lastBucket = new long[LaneCount];
    private readonly byte[] routes = new byte[LaneCount];
    private long serial;

    public (byte Channel, ushort Sequence) Next(ReadOnlySpan<byte> packet)
    {
        // The type byte precedes the fixed-width ActorId in ActorUpdatePacket.
        var actor = BinaryPrimitives.ReadUInt64LittleEndian(packet[1..]);
        var bucket = (int)((actor ^ (actor >> 32)) & (LaneCount - 1));

        lock (lastSend)
        {
            var current = ++serial;
            var lane = bucket;
            // Keep recent actors on their chosen lane, including across wrap.
            if (lastBucket[bucket] != 0 && current - lastBucket[bucket] <= 512)
                lane = routes[bucket];
            else
            {
                // A dormant lane can see a half-range sequence jump. Stock
                // clients would reject fresh packets there for many seconds.
                // At least the most recently used lane is always available.
                while (!CanAdvance(current, lastSend[lane]))
                    lane = (lane + 1) % LaneCount;
            }

            routes[bucket] = (byte)lane;
            lastBucket[bucket] = current;
            lastSend[lane] = current;
            return ((byte)(128 + lane), (ushort)((current - 1) % Period + 1));
        }
    }

    private static bool CanAdvance(long current, long last)
    {
        if (last == 0) return true;
        var distance = (current - last) % Period;
        // Leave room for lost packets at either end of a long quiet period.
        return current - last <= 24000 || distance is >= 1024 and <= 24000;
    }
}
