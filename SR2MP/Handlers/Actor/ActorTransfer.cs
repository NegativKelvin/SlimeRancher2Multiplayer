using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Actor;
using SR2MP.Packets.Utils;
using SR2MP.Shared.Managers;

namespace SR2MP.Handlers.Actor;

[PacketHandler((byte)PacketType.ActorTransfer)]
internal sealed class ActorTransferHandler : BasePacketHandler<ActorTransferPacket>
{
    protected override bool Handle(ActorTransferPacket packet, IPEndPoint? clientEp)
    {
        // Clients claim actors for themselves. Only the server can reassign
        // an actor to a third player on disconnect.
        if (IsServerSide && (clientEp == null ||
            !Main.Server.ClientManager.TryGetClient(clientEp, out var peer) ||
            peer == null || peer.PlayerId != packet.OwnerId))
            return false;

        NetworkActorManager.ApplyOwnership(packet);

        return true;
    }
}