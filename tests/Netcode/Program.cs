using System.Net;
using System.Numerics;
using SR2MP.Components.Player;
using SR2MP.Shared.Utils;

static void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
}

var window = new ActorSequenceWindow();
Check(!window.Accept(0, 1) && !window.Accept(1, 0), "reserved IDs");
Check(window.Accept(65534, 1) && window.Accept(1, 2), "wrap");
Check(window.Accept(65535, 3), "late unrelated actor across wrap");
Check(!window.Accept(65535, 3) && !window.Accept(65535, 4), "duplicate sequence");
Check(!window.Accept(65533, 1), "older pose");
Check(window.Accept(257, 4) && !window.Accept(1, 5), "bounded window");
Check(new ActorSequenceWindow().Accept(1, 1), "new connection");

// Compare against an independent, unwrapped latest-per-actor reference.
// Shuffle bursts and lose 10% across multiple complete counter wraps.
var rng = new Random(42);
var latest = new int[96];
var stress = new ActorSequenceWindow();
var accepted = 0;
var delivered = 0;
for (var first = 1; first <= 200000; first += 100)
{
    foreach (var serial in Enumerable.Range(first, 100).OrderBy(_ => rng.Next()))
    {
        if (rng.Next(10) == 0) continue;
        var actor = rng.Next(1, latest.Length);
        var wire = (ushort)((serial - 1) % 65535 + 1);
        var ok = stress.Accept(wire, actor);
        Check(ok == (serial > latest[actor]), "out-of-order motion");
        if (ok)
        {
            latest[actor] = serial;
            ++accepted;
        }
        Check(!stress.Accept(wire, actor), "duplicate motion");
        ++delivered;
    }
}
Console.WriteLine($"Motion stream: {delivered} delivered, {accepted} fresh. All matched reference.");

var released = new List<int>();
var inbox = new MotionInbox<int>(released.Add);
var a = new IPEndPoint(IPAddress.Loopback, 1234);
var b = new IPEndPoint(IPAddress.Loopback, 5678);
inbox.Enqueue(1, 9, a);
inbox.Enqueue(2, 9, b);
inbox.Enqueue(3, 9, a);
inbox.Enqueue(4, 0); // transfer barrier
inbox.Enqueue(5, 9, a);
Check(inbox.Count == 4 && released.SequenceEqual(new[] { 1 }), "release superseded only");
foreach (var expected in new[] { 3, 2, 4, 5 })
    Check(inbox.TryDequeue(out var value) && value == expected, "peer isolation and barrier");
Check(!inbox.TryDequeue(out _), "queue drained");

var recycled = new int[100000];
void Release(int i) => Interlocked.Increment(ref recycled[i]);
var concurrent = new MotionInbox<int>(Release);
var producer = Task.Run(() =>
{
    for (var i = 0; i < recycled.Length; i++) concurrent.Enqueue(i, i % 50);
});
while (!producer.IsCompleted || concurrent.Count > 0)
    if (concurrent.TryDequeue(out var packet)) Release(packet);
await producer;
Check(recycled.All(n => n == 1), "exactly one release per reader");

const float tick = 0.175f;
Check(SlimeMotion.OwnerFresh(2.7f, -3, tick, true), "jitter tolerance");
Check(!SlimeMotion.OwnerFresh(2.8f, -3, tick, true), "falling slime recovery");
Check(SlimeMotion.OwnerFresh(4.9f, -3, tick, false), "host priority");
Check(SlimeMotion.OwnerFresh(3.9f, 0, tick, true), "idle grace");
Check(!SlimeMotion.OwnerFresh(4.1f, 0, tick, true), "idle recovery");
Check(SlimeMotion.OwnerFresh(5, 3, 0.4f, true), "custom send interval");
Check(!SlimeMotion.AcceptSource(true, "host", "guest"), "local authority");
Check(!SlimeMotion.AcceptSource(false, "a", "b"), "stale sender");
Check(SlimeMotion.AcceptSource(false, "a", "a"), "current sender");
Check(SlimeMotion.AcceptSource(false, "", "a"), "bootstrap owner");
Check(!SlimeMotion.CanInheritVelocity(2, tick) && SlimeMotion.CanInheritVelocity(0.1f, tick), "handoff velocity");
Check(SlimeMotion.BlendDuration(7, 1, tick) == tick, "long gap");
Check(SlimeMotion.BlendDuration(0, 1, tick) == tick, "burst");
Check(SlimeMotion.CoastSeconds(2, 100) * 100 <= 0.25f && SlimeMotion.CoastSeconds(2, 1) <= 0.06f, "coast budget");
Check(SlimeMotion.NextTick(-3, tick) == tick, "no catch-up flood");
foreach (var fps in new[] { 30, 60, 144 })
{
    var remaining = tick;
    var sends = 0;
    for (var frame = 0; frame < fps * 60; frame++)
    {
        remaining -= 1f / fps;
        if (remaining >= 0) continue;
        remaining = SlimeMotion.NextTick(remaining, tick);
        sends++;
    }
    Check(sends == 342, "frame-independent cadence");
}
Console.WriteLine("Inbox, ownership, interpolation and send timing passed.");

var ordered = new OrderedStream();
var calls = new List<int>();
var returns = 0;
bool Receive(ushort n, bool reliable = true) =>
    ordered.Receive(n, reliable, () => calls.Add(n), () => returns++);
Check(Receive(3) && Receive(2) && Receive(2) && calls.Count == 0, "initial gap");
Check(Receive(1) && calls.SequenceEqual(new[] {1, 2, 3}), "gap before buffered successors");
Check(Receive(3) && returns == 2, "ack duplicates and release readers");
for (var i = 4; i < 65535; ++i) Check(Receive((ushort)i), "long transfer");
Check(Receive(1) && Receive(65535) && calls[^2] == 65535 && calls[^1] == 1, "reliable wrap");
ordered.Clear();
calls.Clear();
for (ushort n = 2; n <= 65; ++n) Check(Receive(n), "buffer");
Check(!Receive(66) && returns == 3, "full buffer requests retransmit");
Check(Receive(1) && Receive(66) && calls.SequenceEqual(Enumerable.Range(1, 66)), "retry accepted");
Check(Receive(68), "pending");
ordered.Clear();
Check(returns == 4, "disconnect releases buffered reader");
Check(Receive(100, false) && Receive(102, false) && Receive(101, false) &&
    calls[^1] == 102 && returns == 5, "unreliable skips gaps");
Console.WriteLine("Reliable order, wrap, capacity, retransmit and cleanup passed.");

// Sweep the menu rig's shoulder spacing, arm lengths and handle offset.
// Root rotation and scale must not pull a hand off its grip.
var poses = 0;
foreach (var scale in new[] { 0.85f, 1f, 1.1f })
foreach (var yaw in new[] { 0f, 0.7f, -2.5f, MathF.PI })
for (var pitch = -55; pitch <= 55; pitch++)
{
    var body = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
    var aim = body * Quaternion.CreateFromYawPitchRoll(-12 * MathF.PI / 180, pitch * MathF.PI / 180, 0);
    var r = Vector3.Transform(new Vector3(0.177f, 0, 0), body) * scale;
    var l = -r;
    var desired = Vector3.Transform(new Vector3(0.37f, -0.18f, 0.32f), body) * scale;
    var span = Vector3.Transform(new Vector3(-0.212f, -0.132f, 0.46f), aim) * scale;
    var arm = 0.33492f * scale;
    var wrist = VacpackPose.Fit(desired, span, r, l, 1.95f * arm, 1.95f * arm);
    foreach (var (origin, target, outward) in new[] { (r, wrist, 0.65f), (l, wrist + span, -0.55f) })
    {
        var pole = Vector3.Transform(new Vector3(outward, -1, -0.5f), body);
        var elbow = VacpackPose.Elbow(origin, target, pole, arm, arm);
        Check(Vector3.Distance(origin, target) <= 1.951f * arm, "reachable grip");
        Check(MathF.Abs(Vector3.Distance(origin, elbow) - arm) < 0.0001f, "upper arm length");
        Check(MathF.Abs(Vector3.Distance(elbow, target) - arm) < 0.0001f, "forearm length");
    }
    poses++;
}
var parallel = VacpackPose.Elbow(Vector3.Zero, Vector3.UnitY, Vector3.UnitY, 1, 1);
Check(float.IsFinite(parallel.Length()), "parallel elbow pole");
Console.WriteLine($"{poses} two-handed Vacpack poses passed.");

HostCompatibility.Run(args);
