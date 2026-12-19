using V = System.Numerics.Vector3;

namespace SR2MP.Components.Player;

internal partial class NetworkPlayer
{
    public float ReceivedLookY;

    private sealed class Arm
    {
        internal readonly Transform Upper, Lower, Hand;
        internal readonly float UpperLength, LowerLength;
        internal float Reach => (UpperLength + LowerLength) * 0.975f;

        internal Arm(Transform upper, Transform lower, Transform hand)
        {
            Upper = upper;
            Lower = lower;
            Hand = hand;
            UpperLength = Vector3.Distance(upper.position, lower.position);
            LowerLength = Vector3.Distance(lower.position, hand.position);
        }

        internal void Pose(Vector3 wrist, Vector3 pole, Quaternion rotation)
        {
            var shoulder = Upper.position;
            var elbow = ToUnity(VacpackPose.Elbow(ToVector(shoulder), ToVector(wrist),
                ToVector(pole), UpperLength, LowerLength));
            Upper.rotation = Quaternion.FromToRotation(Lower.position - shoulder, elbow - shoulder) * Upper.rotation;
            Lower.rotation = Quaternion.FromToRotation(Hand.position - Lower.position, wrist - Lower.position) * Lower.rotation;
            Hand.rotation = rotation;
        }
    }

    private Arm? rightArm, leftArm;
    private Quaternion wristFromVac;
    private Vector3 supportOffset;
    private readonly List<(Transform Bone, Quaternion Rotation)> gripFingers = new();

    private static V ToVector(Vector3 v) => new(v.x, v.y, v.z);
    private static Vector3 ToUnity(V v) => new(v.X, v.Y, v.Z);

    private void SetupAnimations()
    {
        if (IsLocal || !animator || !animator.isHuman) return;

        var ru = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
        var rl = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
        var rh = animator.GetBoneTransform(HumanBodyBones.RightHand);
        var lu = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        var ll = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        var lh = animator.GetBoneTransform(HumanBodyBones.LeftHand);
        if (!ru || !rl || !rh || !lu || !ll || !lh) return;

        // Use only the hand-mounted Vacpack. The menu model also has a floor prop.
        var socket = rh.Find("vacAttach");
        if (!socket) return;
        var weapon = socket.Find("vacStandard");
        if (!weapon) return;
        var mesh = weapon.Find("mesh_Vac");
        if (!mesh) return;
        var handle = mesh.Find("bone_vac_handle");
        var hub = mesh.Find("vac_export_mesh_vac_handle");
        if (!handle || !hub) return;

        // The menu prop is oversized for a two-handed stance. Keep the
        // original wrist socket and resize only this remote visual.
        weapon.localScale = Vector3.one * 0.85f;
        rightArm = new Arm(ru, rl, rh);
        leftArm = new Arm(lu, ll, lh);
        wristFromVac = Quaternion.Inverse(socket.localRotation);

        // Locate the middle of the usable bar, then move from palm to wrist.
        var palm = Vector3.Lerp(hub.position, handle.position, 0.72f);
        supportOffset = socket.InverseTransformDirection(palm - rh.position)
            + (Vector3.up * 0.052f - Vector3.forward * 0.11f) * rh.lossyScale.x;

        gripFingers.Clear();
        foreach (var finger in new[] { "Index", "Middle", "Ring", "Pinkie" })
        {
            CacheGrip(lh, "l" + finger, false);
            CacheGrip(rh, "r" + finger, true);
        }
    }

    private void CacheGrip(Transform hand, string name, bool right)
    {
        var first = hand.Find(name + "1J");
        if (!first) return;
        var second = first.Find(name + "2J");
        if (!second) return;
        var third = second.Find(name + "3J");
        if (!third) return;
        var baseRotation = right ? Quaternion.Euler(0, 180, 0) : Quaternion.identity;
        gripFingers.Add((first, baseRotation * Quaternion.Euler(0, 0, 24)));
        gripFingers.Add((second, Quaternion.Euler(0, 0, 60)));
        gripFingers.Add((third, Quaternion.Euler(0, 0, 48)));
    }

    private void PoseVacpack()
    {
        if (IsLocal || !hasAnimationController || rightArm == null || leftArm == null) return;
        if (!rightArm.Hand || !leftArm.Hand || rightArm.Reach <= 0 || leftArm.Reach <= 0) return;

        var body = transform.rotation;
        var pitch = Mathf.Clamp(Mathf.DeltaAngle(0, ReceivedLookY), -55f, 55f);
        var aim = body * Quaternion.Euler(pitch, -12f, 0);
        var right = rightArm.Upper.position;
        var left = leftArm.Upper.position;
        var center = (right + left) * 0.5f;
        var desired = center + body * new Vector3(0.37f, -0.18f, 0.32f) * transform.lossyScale.x;
        var span = aim * supportOffset;
        var wrist = ToUnity(VacpackPose.Fit(ToVector(desired), ToVector(span),
            ToVector(right), ToVector(left), rightArm.Reach, leftArm.Reach));

        rightArm.Pose(wrist, body * new Vector3(0.65f, -1f, -0.55f), aim * wristFromVac);
        leftArm.Pose(wrist + span, body * new Vector3(-0.55f, -1f, -0.4f),
            aim * Quaternion.Euler(0, 90, 0));
        foreach (var (bone, rotation) in gripFingers)
            if (bone) bone.localRotation = rotation;
    }
}
