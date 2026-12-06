# Concurrent updates

State-changing requests for a junction share a PostgreSQL row-level lock on its
`JunctionStates` row. Runtime commands and background transitions also use a
per-junction `SemaphoreSlim` inside each API process; the database lock is the
cross-process serialization mechanism. The lock is acquired inside a database
transaction, and the updated runtime/controller state and its audit entry are
committed together.

Telemetry ingestion takes the same junction row lock before checking its event
and sequence cursors. It updates the queue with an atomic PostgreSQL
`INSERT ... ON CONFLICT ... DO UPDATE` expression. The telemetry event,
sequence cursor, queue update, and audit record share one transaction, so they
all commit or roll back together. The per-vehicle cursor lock additionally
serializes sequence checks for a vehicle.

This prevents lost concurrent writes across multiple API processes, provided
each process is connected to the same PostgreSQL database and has loaded the
junction configuration. It is not complete multi-instance read synchronization:
the API keeps a process-local runtime cache, so a state `GET` or a junction
registered after another process started can be stale or not yet visible there.
Use one API instance unless that cache is replaced or synchronized.
