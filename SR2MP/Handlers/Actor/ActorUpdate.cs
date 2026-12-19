using System.Net;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Actor;
using SR2MP.Packets.Utils;
using SR2MP.Shared.Utils;

namespace SR2MP.Handlers.Actor;

[PacketHandler((byte)PacketType.ActorUpdate)]
internal sealed class ActorUpdateHandler : BasePacketHandler<ActorUpdatePacket>
{
    protected override bool Handle(ActorUpdatePacket packet, IPEndPoint? clientEp)
    {
        if (!ActorManager.Actors.TryGetValue(packet.ActorId.Value, out var model))
            return false;

        var actor = model.Cast<ActorModel>();

        if (!actor.TryGetNetworkComponent(out var networkComponent))
        {
            actor.lastPosition = packet.Position;
            actor.lastRotation = packet.Rotation;
            return false;
        }

        // A delayed update from the previous simulator must not overwrite the
        // model, teleport a sleeping actor, or be forwarded to other peers.
        if (networkComponent.isSlime)
        {
            if (!IsServerSide && networkComponent.LocallyOwned) return false;
            if (IsServerSide)
            {
                if (clientEp == null || !Main.Server.ClientManager.TryGetClient(clientEp, out var peer) ||
                    peer == null || !SlimeMotion.AcceptSource(networkComponent.LocallyOwned,
                        networkComponent.CurrentOwnerId, peer.PlayerId))
                    return false;

                if (string.IsNullOrEmpty(networkComponent.CurrentOwnerId))
                    networkComponent.ChangeOwner(peer.PlayerId);
            }
        }

        actor.lastPosition = packet.Position;
        actor.lastRotation = packet.Rotation;
        networkComponent.OnNetworkWorldUpdate(packet);

        if (networkComponent.RegionMember?._hibernating == true)
        {
            networkComponent.transform.position = packet.Position;
            networkComponent.transform.rotation = packet.Rotation;
        }

        return true;
    }
}