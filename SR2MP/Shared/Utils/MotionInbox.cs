using System.Net;

namespace SR2MP.Shared.Utils;

// One producer and one game-thread consumer. Each non-motion packet is a
// barrier so a late pose can never replace a pose before a transfer or spawn.
internal sealed class MotionInbox<T> where T : struct
{
    private readonly record struct Key(long Barrier, IPEndPoint? Peer, long Actor);
    private readonly Queue<(Key Key, T Packet)> queue = new();
    private readonly Dictionary<Key, T> motion = new();
    private readonly Action<T> release;
    private long barrier;

    public MotionInbox(Action<T> release) => this.release = release;

    public int Count
    {
        get { lock (queue) return queue.Count; }
    }

    public void Enqueue(T packet, long actor, IPEndPoint? peer = null)
    {
        T previous;
        lock (queue)
        {
            if (actor == 0)
            {
                ++barrier;
                queue.Enqueue((default, packet));
                return;
            }

            var key = new Key(barrier, peer, actor);
            if (!motion.TryGetValue(key, out previous))
            {
                motion.Add(key, packet);
                queue.Enqueue((key, default));
                return;
            }
            motion[key] = packet;
        }
        release(previous);
    }

    public bool TryDequeue(out T packet)
    {
        lock (queue)
        {
            if (!queue.TryDequeue(out var entry))
            {
                packet = default;
                return false;
            }

            if (entry.Key.Actor == 0)
                packet = entry.Packet;
            else
                motion.Remove(entry.Key, out packet);
            return true;
        }
    }
}
