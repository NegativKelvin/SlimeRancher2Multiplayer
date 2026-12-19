using V = System.Numerics.Vector3;

namespace SR2MP.Components.Player;

// Solve in world space. The two wrists share a fixed separation in Vacpack space.
internal static class VacpackPose
{
    internal static V Fit(V wrist, V separation, V right, V left, float rightReach, float leftReach)
    {
        // Move the entire grip to keep the support hand on the handle.
        for (var pass = 0; pass < 4; pass++)
        {
            wrist = Limit(wrist, right, rightReach);
            wrist = Limit(wrist, left - separation, leftReach);
        }
        return wrist;
    }

    private static V Limit(V point, V center, float reach)
    {
        var d = point - center;
        return d.LengthSquared() <= reach * reach ? point : center + V.Normalize(d) * reach;
    }

    internal static V Elbow(V shoulder, V wrist, V pole, float upper, float lower)
    {
        var delta = wrist - shoulder;
        var distance = delta.Length();
        if (distance < 0.0001f) return shoulder + V.UnitY * -upper;

        var axis = delta / distance;
        var bend = pole - axis * V.Dot(pole, axis);
        if (bend.LengthSquared() < 0.000001f)
            bend = V.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? V.UnitY : V.UnitX);

        var along = (upper * upper - lower * lower + distance * distance) / (2 * distance);
        var height = MathF.Sqrt(MathF.Max(0, upper * upper - along * along));
        return shoulder + axis * along + V.Normalize(bend) * height;
    }
}
