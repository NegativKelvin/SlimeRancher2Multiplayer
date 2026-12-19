# Slime motion and packet delivery

This branch targets SR2MP 0.3.9. It keeps the existing UDP packet layout and default send interval. For full behavior, run the same build on both computers. With a stock guest, the host can filter stale positions and recover authority. The guest still uses its own timing and interpolation. Mixed versions need a live test.

## Changes

- The receiver keeps a 256-packet history per peer for actor motion. Late updates can still reach unrelated actors. A newer pose for the same actor supersedes older poses.
- The game thread consumes a snapshot of queued packets each frame. It combines redundant poses from the same sender and actor between non-motion packets. Spawn, transfer, and other events separate these batches.
- The host checks who sent a slime pose before changing the model or forwarding the pose. Joining clients wait for a current owner. Active owners keep control across nearby scans.
- With default timing the host can recover a vertically moving slime after 2.75 seconds of silence, or an idle slime after 4 seconds. The next scan can take another 2 seconds. Clients wait 2.25 seconds longer. A paused simulation also pauses recovery.
- Remote slimes blend between positions. Prediction stops after 60 ms or 0.25 game units. On takeover the new simulator wakes the body and uses velocity only if the last sample is at most three send intervals old.
- Ordered reliable messages wait for missing predecessors. At capacity the receiver withholds acknowledgement so the sender can retry. The existing sender retry limit still applies. A permanently missing reliable message can stall its stream until reconnect.

## Test

Run the following from the repository root. The standalone tests require the .NET 8 SDK and no game assets.

```text
dotnet run --project tests/Netcode -c Release
dotnet build SR2MP -c Release
```

The mod build requires local game, MelonLoader and Starlight references in the ignored SR2MP/libraries folder. The output is SR2MP/bin/Release/net6.0/SR2MP.dll.

## Multiplayer test plan

1. Close the game. Back up the original SR2MP.dll outside Mods. Replace it with the test build. Leave HostSlimeRecovery.dll out. The previous standalone patch targets the same ownership check.
2. Host a test save. Join near pink and cotton slimes. Launch one of each from both computers. Compare time to land and final position on both screens.
3. Repeat while a player crosses a region boundary, captures a slime, disconnects mid-flight, and rejoins. Check for duplicate slimes, unexpected vacuum releases and suspended bodies.
4. Exchange refinery items during motion. Check that both totals agree. Repeat with a stock guest to test compatibility.
5. To roll back, close the game and restore the original DLL.

The automated tests cover packet ordering, loss, wraparound, buffer recycling, timing and ownership policy. They do not run Unity physics or verify live multiplayer behavior.
