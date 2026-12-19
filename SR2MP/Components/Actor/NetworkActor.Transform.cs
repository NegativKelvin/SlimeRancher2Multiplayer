using SR2MP.Packets.Actor;
using SR2MP.Shared.Utils;

namespace SR2MP.Components.Actor;

internal sealed partial class NetworkActor
{
    public Vector3 previousPosition;
    public Vector3 nextPosition;
    private Vector3 lastSentPosition;
    
    public Quaternion previousRotation;
    public Quaternion nextRotation;
    private Quaternion lastSentRotation;
    
    private Vector3 lastSentVelocity;
    
    public float interpolationStart;
    public float interpolationEnd;

    private bool hasMotion;
    private float blendDuration;

    private void ResetMotion()
    {
        hasMotion = false;
        blendDuration = 0;
        interpolationStart = interpolationEnd = 0;
        savedVelocity = Vector3.zero;
    }

    private const int ForceSendInterval = 10;
    private int skippedUpdates;
    private int stillPoseRepeats;
    private bool staggerInitialized;

    public void OnNetworkWorldUpdate(ActorUpdatePacket packet)
    {
        if (LocallyOwned || IsDestroyed)
            return;

        UpdateOwnerValidity();

        previousPosition   = transform.position;
        previousRotation   = transform.rotation;
        nextPosition       = packet.Position;
        nextRotation       = packet.Rotation;
        savedVelocity      = packet.Velocity;
        var now = UnityEngine.Time.unscaledTime;
        blendDuration = isSlime && hasMotion
            ? SlimeMotion.BlendDuration(now - interpolationStart, blendDuration, Timers.ActorTimer)
            : Timers.ActorTimer;
        hasMotion = true;
        interpolationStart = now;
        interpolationEnd = now + blendDuration;

        // Do not sweep a teleported slime through the level.
        if (isSlime && (nextPosition - previousPosition).sqrMagnitude > 144f)
        {
            previousPosition = nextPosition;
            previousRotation = nextRotation;
        }
    }
    
    private void UpdateInterpolation()
    {
        if (LocallyOwned || IsDestroyed || interpolationEnd <= interpolationStart)
            return;

        var now = UnityEngine.Time.unscaledTime;

        if (now <= interpolationEnd)
        {
            var t = Mathf.InverseLerp(interpolationStart, interpolationEnd, now);

            transform.position = Vector3.Lerp(previousPosition, nextPosition, t);
            transform.rotation = Quaternion.Lerp(previousRotation, nextRotation, t);
        }
        else
        {
            var coast = isSlime
                ? SlimeMotion.CoastSeconds(now - interpolationEnd, savedVelocity.magnitude)
                : 0f;
            transform.position = nextPosition + savedVelocity * coast;
            transform.rotation = nextRotation;
        }

        // Replica slime bodies are frozen. Apply velocity once, on handoff.
        if (!isSlime && rigidbody)
            rigidbody.velocity = savedVelocity;
    }

    private void SendWorldUpdate()
    {
        var currentPosition = transform.position;
        var currentRotation = transform.rotation;
        var currentVelocity = rigidbody ? rigidbody.velocity : Vector3.zero;

        if (!staggerInitialized)
        {
            var id = ActorId;

            if (id.Value != 0)
            {
                skippedUpdates = (int)(id.Value % ForceSendInterval);
                staggerInitialized = true;
            }
        }

        var changed = currentPosition != lastSentPosition
                   || currentRotation != lastSentRotation
                   || currentVelocity != lastSentVelocity;

        if (!SlimeMotion.SendPose(changed, isSlime && Main.Server.IsRunning, ForceSendInterval,
                ref skippedUpdates, ref stillPoseRepeats))
            return;

        lastSentPosition = currentPosition;
        lastSentRotation = currentRotation;
        lastSentVelocity = currentVelocity;

        previousPosition = currentPosition;
        previousRotation = currentRotation;
        nextPosition     = currentPosition;
        nextRotation     = currentRotation;

        var actorId = ActorId;

        if (actorId.Value == 0)
            return;

        Main.SendToAllOrServer(new ActorUpdatePacket
        {
            ActorId  = actorId,
            Position = currentPosition,
            Rotation = currentRotation,
            Velocity = currentVelocity
        });
    }
}