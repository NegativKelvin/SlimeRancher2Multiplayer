namespace SR2MP.Shared.Utils;

// Receive-side state for one (peer, channel, packet type). Callbacks only
// enqueue on the dispatcher or return a pooled reader. No gameplay runs here.
internal sealed class OrderedStream
{
    private const int Capacity = 64;
    private readonly Dictionary<ushort, (Action Deliver, Action Release)> pending = new();
    private ushort last;

    private static ushort Next(ushort previous)
        => previous == ushort.MaxValue ? (ushort)1 : (ushort)(previous + 1);

    // False means leave unacknowledged so a reliable sender can retry.
    public bool Receive(ushort sequence, bool reliable, Action deliver, Action release)
    {
        if (sequence == 0)
        {
            release();
            return false;
        }

        var distance = (sequence - last + 65535) % 65535;
        if (last != 0 && (distance == 0 || distance > 32767))
        {
            release();
            return true;
        }

        if (reliable && sequence != Next(last))
        {
            if (pending.ContainsKey(sequence))
            {
                release();
                return true;
            }
            if (pending.Count == Capacity)
            {
                release();
                return false;
            }
            pending.Add(sequence, (deliver, release));
            return true;
        }

        last = sequence;
        deliver();
        while (pending.Remove(Next(last), out var ready))
        {
            last = Next(last);
            ready.Deliver();
        }
        return true;
    }

    public void Clear()
    {
        foreach (var item in pending.Values) item.Release();
        pending.Clear();
        last = 0;
    }
}
