namespace SR2MP.Shared.Utils;

// All times are seconds. Keep simulation ownership independent of render FPS.
internal static class SlimeMotion
{
    public static bool OwnerFresh(float age, float verticalSpeed, float interval, bool host)
    {
        // Idle actors can skip nine sends. Give the host first chance to recover.
        var timeout = MathF.Max(15 * interval, MathF.Abs(verticalSpeed) > 0.25f ? 2.75f : 4f);
        return age < timeout + (host ? 0 : 2.25f);
    }

    public static bool AcceptSource(bool local, string owner, string sender)
        => !local && sender.Length != 0 && (string.IsNullOrEmpty(owner) || owner == sender);

    public static float BlendDuration(float gap, float previous, float interval)
    {
        // Coalesced packets and gaps must not stretch subsequent interpolation.
        if (gap < interval * 0.45f || gap > interval * 1.8f)
            return interval;
        var smoothed = previous > 0 ? previous * 0.75f + gap * 0.25f : gap;
        return Math.Clamp(smoothed, interval * 0.65f, interval * 1.15f);
    }

    public static float CoastSeconds(float late, float speed)
        => speed > 0.01f ? Math.Clamp(late, 0f, MathF.Min(0.06f, 0.25f / speed)) : 0f;

    public static bool CanInheritVelocity(float age, float interval)
        => age >= 0 && age <= 3 * interval;

    // The final moving pose may be lost. Repeat the latest still pose twice
    // before settling into the normal heartbeat, without replaying old poses.
    public static bool SendPose(bool changed, bool hostSlime, int heartbeat,
        ref int skipped, ref int repeats)
    {
        if (changed)
        {
            skipped = 0;
            repeats = hostSlime ? 2 : 0;
            return true;
        }

        var interval = hostSlime && repeats > 0 ? 3 - repeats : heartbeat;
        if (++skipped < interval) return false;
        skipped = 0;
        if (repeats > 0) --repeats;
        return true;
    }

    public static float NextTick(float remainder, float interval)
        => remainder > -interval ? remainder + interval : interval;
}
