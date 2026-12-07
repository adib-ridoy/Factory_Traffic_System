# Junction control policy

## Manual commands

- The most recently accepted manual green request wins. It replaces the pending
  target while the controller is in yellow or all-red; the required clearance
  timing is not restarted or skipped.
- Every manual request renews a five-minute override lease. On expiry, the
  junction returns to automatic mode without changing the displayed signal
  state or bypassing an in-progress clearance.
- `RETURN_TO_AUTOMATIC` cancels the lease immediately, while preserving any
  required clearance sequence.

## Emergency arbitration

- An accepted emergency-vehicle arrival preempts manual mode and requests the
  configured movement group for the most recently updated emergency queue.
  Emergency requests still use the normal yellow/all-red clearances.
- Manual commands are rejected while the junction is in emergency mode.
- When all emergency queues reach zero, control returns to automatic mode; a
  manual override is not resumed. Any already-started clearance is completed
  safely.
- A degraded junction remains fail-safe; emergency requests do not clear its
  degraded state.

## Controller simulation and failures

- A new desired signal plan creates a pending controller command with a
  30-second acknowledgement deadline. The transition timer starts only after
  the desired signals are acknowledged. The longer window allows an operator
  to respond in the local controller simulator; a timeout still enters the
  degraded fail-safe state.
- `POST /api/controller/ack` accepts `ACK`, `NACK`, `OFFLINE`, and
  `DELAYED_ACK`. An ACK without `actualSignals` simulates the controller
  applying the desired plan; supplied signals simulate observed actual state.
- NACK, OFFLINE, timeout, or desired/actual divergence moves the junction to
  `DEGRADED` with desired signals set to all-red. For NACK, OFFLINE, and
  timeout, actual signals are marked unknown rather than assuming the command
  was applied. A reported divergent signal plan remains recorded as observed.
- A delayed ACK is scheduled by a background worker, defaults to three seconds,
  and is ignored if the command has since been superseded or timed out.

## Automatic queue scheduling

- Accepted vehicle arrivals and clearances trigger scheduling in automatic
  mode. The scheduler uses queue count, vehicle priority, oldest waiting time,
  and the documented deterministic tie-breakers.
- The controller must first confirm the initial all-red plan. Queued movement
  then waits through the two-second all-red clearance and receives a new
  controller command for green; every subsequent movement change still goes
  through the five-second yellow and two-second all-red clearances.
- A queue becoming empty does not degrade a junction. With no eligible demand,
  the junction remains in its current confirmed state until new demand arrives.
- Telemetry currently identifies only a direction. Automatic scheduling skips
  a queued direction if its configuration maps that direction to multiple
  movement groups, because the event does not identify which movement it needs.
