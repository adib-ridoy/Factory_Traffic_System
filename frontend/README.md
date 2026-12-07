# Factory Traffic Operator Console

For a one-command setup that runs the database, API, and console without
host-installed .NET or Node.js, use the
[root Docker Compose instructions](../README.md#run-the-whole-project-with-docker).

The React console monitors junction state and queues from `GET /api/junctions`.
It polls every two seconds and provides telemetry, manual control, controller
simulation, junction creation, and a concurrent stress test.

## Run locally

Prepare PostgreSQL, configure the API connection string, apply migrations, and
start the API using the steps in the [root README](../README.md#configure-and-run-locally).
Then, from `frontend`, install dependencies and start Vite:

```powershell
npm.cmd ci
npm.cmd run dev
```

Open the local URL printed by Vite (normally `http://localhost:5173`). Its
`/api` proxy forwards requests to `http://localhost:5289`, so browser CORS
configuration is not required.

If the API uses a different address, set `VITE_API_PROXY_TARGET` before starting
Vite.

## Verify

```powershell
npm.cmd run build
npm.cmd run lint
```

The dashboard displays desired signals separately from controller-confirmed
actual signals. A newly created junction starts with an unconfirmed all-red
controller command; submit a controller `ACK` from the console to confirm it.

Select a junction to inspect its queues, mode, and signals. Use the telemetry
controls to record arrivals and clearances, the command controls to request a
manual movement or return to automatic mode, and the controller controls to
simulate ACK/NACK/OFFLINE responses. Junction creation is available from the
console. The **Concurrent Stress Test** sends a rapid batch of mixed events;
watch the selected junction refresh to see the resulting state.

The [API HTTP examples](../src/FactoryTraffic.Api/FactoryTraffic.http) provide
request bodies for the same key API flows.
