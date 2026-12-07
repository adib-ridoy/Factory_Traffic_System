# Factory Traffic System

Factory Traffic System is an ASP.NET Core API backed by PostgreSQL. It models
junction phases, signal plans, queues, controller acknowledgements, and an
immutable audit history. Junction configuration and runtime phase information,
including transition deadlines, are persisted across application restarts.

## Restart recovery

Persisted phase and deadline values describe where the controller was when the
application last saved state. They are not proof of the controller's current
signals after a process restart. The runtime store records those saved values
in a `STATE_RECOVERED` audit entry, then reconciles each junction as follows:

1. Reload the persisted configuration, phase, mode, movement target, and
   transition deadline.
2. Treat actual controller signals as unknown, discard the old transition
   deadline for scheduling, and request an all-red signal plan. Any older
   pending command is superseded. A still-valid all-red recovery command is
   reused if another application instance already started recovery.
3. Keep the junction at all-red while waiting for an acknowledgement. The
   application does not mark the actual signals as red merely because it sent
   the command.
4. After an acknowledgement confirms all-red, start a fresh two-second
   all-red clearance. Only then may a pending movement be commanded. That new
   signal plan remains unconfirmed until a controller acknowledgement arrives.
5. A mismatching report, NACK, OFFLINE response, or timeout leaves the junction
   in degraded fail-safe. Unknown actual signals remain unknown.

This deliberately does not resume a saved deadline as though time spent while
the application was stopped were verified clearance time. For a manual mode
whose lease elapsed during downtime, recovery returns the junction to automatic.

The current controller is simulated through `POST /api/controller/ack`. Send an
`ACK` for the junction's pending recovery command only after the simulated
controller has reached the requested all-red plan. In a hardware deployment,
the command dispatch and acknowledgement transport should be provided by the
controller adapter; the same rule applies: wait for confirmed actual signals
before advancing the state machine.

See [CONTROL_POLICY.md](./CONTROL_POLICY.md) for controller and arbitration
policies, and [CONCURRENCY.md](./CONCURRENCY.md) for database concurrency
behavior and multi-instance limitations.

## Operator console

The React console provides live junction monitoring, queue telemetry, operator
commands, controller simulation, junction configuration, and a concurrent
stress test. See [frontend/README.md](./frontend/README.md) for local run and
verification instructions.
