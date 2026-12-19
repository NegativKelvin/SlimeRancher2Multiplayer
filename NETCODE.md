# Slime motion and packet delivery

Netcode test 3 targets SR2MP 0.3.9. Install the new DLL on the host. Guests can keep stock 0.3.9, netcode.1 or netcode.2 for the host routing improvements. Guests need their own update for local interpolation, local physics changes and the two-handed Vacpack pose. Mixed versions still need a live game test.

## Host-only routing

The UDP header, actor payload and nominal update interval stay the same. Stock receivers order updates by channel and packet type. The host distributes actor poses across channel bytes 128 through 255. The sequence counter still advances once per recipient across all actors, as expected by netcode.1 and netcode.2. The host avoids sending a large sequence jump to a dormant channel. Incoming guest motion still uses the per-actor history.

Player, gadget preview, drone and refinery packets use channels 16 through 127 according to player, station or item ID. Unrelated IDs can share a channel. When that happens, the stock receiver can still drop a late pose or wait for a missing predecessor. No host routing scheme changes how a guest handles packets internally.

A host-controlled slime that stops changing sends its current pose again after one and three ticks. At default settings these occur after about 175 ms and 525 ms. These repeats can cover a lost landing packet. They do not guarantee delivery.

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

For the optional UDP loopback test, append ` -- <host-dll> <guest-dll> [other-guest-dlls]` to the test command. Supply trusted local builds only. The test calls each assembly's sender and ordering logic in both directions, with shuffled batches of 64 actors, simulated loss, duplicates and a same-actor reversal. It does not start Unity or simulate an entire game session.

The mod build requires local game, MelonLoader and Starlight references in the ignored SR2MP/libraries folder. The output is SR2MP/bin/Release/net6.0/SR2MP.dll.

## Multiplayer test plan

1. Close the game. Back up the original SR2MP.dll outside Mods. Replace it with the test build. Leave HostSlimeRecovery.dll out. The previous standalone patch targets the same ownership check.
2. Host a test save. Join near pink and cotton slimes. Launch one of each from both computers. Compare time to land and final position on both screens.
3. Repeat while a player crosses a region boundary, captures a slime, disconnects mid-flight, and rejoins. Check for duplicate slimes, unexpected vacuum releases and suspended bodies.
4. Exchange refinery items during motion. Check that both totals agree. Repeat with a stock guest to test compatibility.
5. To roll back, close the game and restore the original DLL.

The automated tests cover packet ordering, loss, wraparound, buffer recycling, timing and ownership policy. They do not run Unity physics or verify live multiplayer behavior.
