using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Loader;
using SR2MP.Shared.Utils;

internal static class HostCompatibility
{
    private const byte ActorUpdate = 21;
    private const byte Ordered = 2;

    private static byte[] Pose(long actor)
    {
        var packet = new byte[49];
        packet[0] = ActorUpdate;
        BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(1), actor);
        return packet;
    }

    private static void Check(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException(message);
    }

    public static void Run(string[] args)
    {
        var skipped = 0;
        var repeats = 0;
        var emitted = new List<int>();
        for (var tick = 0; tick <= 23; ++tick)
            if (SlimeMotion.SendPose(tick == 0, true, 10, ref skipped, ref repeats))
                emitted.Add(tick);
        Check(emitted.SequenceEqual(new[] { 0, 1, 3, 13, 23 }), "bounded landing repeats");
        for (var tick = 0; tick <= 10; ++tick)
            Check(SlimeMotion.SendPose(tick == 0, false, 10, ref skipped, ref repeats) == (tick % 10 == 0),
                "original guest cadence");

        Check(HostMotionChannels.ForPlayer("PLAYER_000000001") !=
              HostMotionChannels.ForPlayer("PLAYER_000000002"), "separate player streams");
        Check(HostMotionChannels.ForId(1) != HostMotionChannels.ForId(2), "separate item streams");
        Check(HostMotionChannels.ForId(long.MinValue) is >= 16 and < 128, "channel range");
        var collision = new HostMotionChannels();
        var first = collision.Next(Pose(1));
        var other = collision.Next(Pose(129));
        var same = collision.Next(Pose(1));
        Check(first.Channel == other.Channel && first.Channel == same.Channel &&
              first.Sequence < other.Sequence && other.Sequence < same.Sequence, "shared lane order");

        var sender = new HostMotionChannels();
        var updated = new ActorSequenceWindow();
        var last = new ushort[256];
        var active = Pose(1);
        var dormant = Pose(2);
        for (var i = 1; i <= 200000; i++)
        {
            var payload = i % 40000 == 1 ? dormant : active;
            var (channel, sequence) = sender.Next(payload);
            Check(channel >= 128 && sequence == (i - 1) % 65535 + 1, "shared motion counter");
            var previous = last[channel];
            Check(previous == 0 || (ushort)(sequence - previous) is > 0 and <= 32768, "stock lane wrap");
            last[channel] = sequence;
            Check(updated.Accept(sequence, payload[1]), "updated receiver");
        }

        Check(new HostMotionChannels().Next(active).Sequence == 1, "independent recipient");
        Console.WriteLine("200000 host updates passed, including dormant channels and counter wraps.");

        if (args.Length == 0) return;
        if (args.Length < 2) throw new ArgumentException("Supply a host DLL and one or more receiver DLLs.");
        var host = Load(args[0]);
        foreach (var path in args.Skip(1))
        {
            var guest = Load(path);
            TestReceiver(host, guest, Path.GetFileName(path));
            TestReceiver(guest, host, "reverse compatibility", false);
        }
    }

    private static Assembly Load(string file)
    {
        var context = new AssemblyLoadContext(Path.GetFileName(file), isCollectible: true);
        using var input = File.OpenRead(file);
        return context.LoadFromStream(input);
    }

    // Optional integration test. Exercise the built sender on loopback and run
    // the actual ordering method from a separate stock or upgraded assembly.
    private static void TestReceiver(Assembly host, Assembly guest, string label, bool routed = true)
    {
        var manager = host.GetType("SR2MP.Server.Managers.NetworkManager", true)!;
        var send = manager.GetMethod("Send")!;
        var types = send.GetParameters();
        var test = typeof(HostCompatibility).GetMethod(nameof(Loopback), BindingFlags.NonPublic | BindingFlags.Static)!;
        test.MakeGenericMethod(Nullable.GetUnderlyingType(types[2].ParameterType)!, types[3].ParameterType)
            .Invoke(null, new object[] { manager, send, guest, label, routed });
    }

    private delegate void Sender<R, C>(ReadOnlySpan<byte> payload, IPEndPoint peer, R? mode, C channel)
        where R : struct;

    private static void Loopback<R, C>(Type manager, MethodInfo send, Assembly guest, string label, bool routed) where R : struct
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var recipient = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        recipient.Client.ReceiveTimeout = 2000;
        var peer = (IPEndPoint)recipient.Client.LocalEndPoint!;
        var source = (IPEndPoint)socket.Client.LocalEndPoint!;
        var instance = Activator.CreateInstance(manager)!;
        const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Instance;
        manager.GetField("udpClient", fields)!.SetValue(instance, socket);
        manager.GetField("isRunning", fields)!.SetValue(instance, true);
        var reliability = manager.Assembly.GetType("SR2MP.Shared.Managers.ReliabilityManager", true)!;
        manager.GetField("reliabilityManager", fields)!.SetValue(instance,
            Activator.CreateInstance(reliability, new object?[] { null }));
        var transmit = send.CreateDelegate<Sender<R, C>>(instance);
        var receive = Receiver(guest, source);
        var original = Receiver(guest, source);
        var baseline = 0;
        var delivered = 0;
        var random = new Random(51);
        for (var round = 0; round < 100; round++)
        {
            var packets = new List<byte[]>();
            for (var actor = 1; actor <= 64; actor++)
            {
                var pose = Pose(actor);
                transmit(pose, peer, (R)Enum.ToObject(typeof(R), Ordered), (C)Enum.ToObject(typeof(C), 4));
                IPEndPoint? remote = null;
                var bytes = recipient.Receive(ref remote);
                Check(bytes.Length == 62 && bytes[0] == ActorUpdate && bytes[8] == Ordered &&
                      bytes.AsSpan(13).SequenceEqual(pose), "wire format");
                Check(routed ? bytes[7] >= 128 : bytes[7] == 4, "motion channel");
                if (random.Next(10) != 0) packets.Add(bytes);
            }

            foreach (var bytes in packets.OrderBy(_ => random.Next()))
            {
                var sequence = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(9));
                var actor = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(14));
                if (original(4, sequence, actor)) baseline++;
                Check(receive(bytes[7], sequence, actor), "unrelated pose discarded");
                Check(!receive(bytes[7], sequence, actor), "duplicate pose accepted");
                delivered++;
            }
        }
        // Two successive poses from the same actor must stay ordered.
        var late = new List<byte[]>();
        for (var i = 0; i < 2; i++)
        {
            transmit(Pose(42), peer, (R)Enum.ToObject(typeof(R), Ordered), (C)Enum.ToObject(typeof(C), 4));
            IPEndPoint? remote = null;
            late.Add(recipient.Receive(ref remote));
        }
        Check(receive(late[1][7], BinaryPrimitives.ReadUInt16LittleEndian(late[1].AsSpan(9)), 42) &&
              !receive(late[0][7], BinaryPrimitives.ReadUInt16LittleEndian(late[0].AsSpan(9)), 42),
              "late pose must not rewind an actor");

        Console.WriteLine($"{label} - {delivered}/6400 delivered after simulated loss. " +
            $"Accepted {baseline} with channel 4 and {delivered} with actual sender.");

    }

    private static Func<byte, ushort, long, bool> Receiver(Assembly guest, IPEndPoint sender)
    {
        var window = guest.GetType("SR2MP.Shared.Utils.ActorSequenceWindow");
        if (window != null)
        {
            var accept = window.GetMethod("Accept")!.CreateDelegate<Func<ushort, long, bool>>(Activator.CreateInstance(window));
            return (_, sequence, actor) => accept(sequence, actor);
        }

        var type = guest.GetType("SR2MP.Shared.Managers.ReliabilityManager", true)!;
        var manager = Activator.CreateInstance(type, new object?[] { null });
        var method = type.GetMethod("ShouldProcessOrderedPacket")!;
        var parameters = method.GetParameters();
        var mode = Enum.ToObject(parameters[4].ParameterType, Ordered);
        return (channel, seq, _) => (bool)method.Invoke(manager, new object?[]
            { sender, seq, ActorUpdate, Enum.ToObject(parameters[3].ParameterType, channel), mode, null })!;
    }
}
