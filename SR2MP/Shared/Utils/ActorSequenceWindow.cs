namespace SR2MP.Shared.Utils;

// The wire sequence is shared by all actors from one peer. Only a newer
// position for the SAME actor supersedes a late position in this window.
internal sealed class ActorSequenceWindow
{
    private const int Capacity = 256;
    private readonly (long Serial, long Actor)[] slots = new (long, long)[Capacity];
    private long newest;
    private ushort last;

    // Called by the single receive loop. Sequence zero is skipped on the wire.
    public bool Accept(ushort sequence, long actor)
    {
        if (sequence == 0 || actor == 0) return false;

        var delta = (int)sequence - last;
        if (delta > 32767) delta -= 65535;
        if (delta < -32767) delta += 65535;

        var serial = last == 0 ? Capacity : newest + delta;
        if (serial > newest)
        {
            newest = serial;
            last = sequence;
        }
        else
        {
            if (newest - serial >= Capacity) return false;
            for (var i = newest; i >= serial; --i)
            {
                var slot = slots[i % Capacity];
                if (slot.Serial == i && (slot.Actor == actor || i == serial))
                    return false;
            }
        }

        slots[serial % Capacity] = (serial, actor);
        return true;
    }
}
