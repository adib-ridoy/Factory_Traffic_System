# Factory Traffic System

Factory Traffic System is a junction traffic-control prototype with an
ASP.NET Core API, PostgreSQL persistence, a domain safety state machine, and a
React operator console. It models configured movement groups, vehicle queues,
controller acknowledgements, and an immutable audit history. It is a simulation
and development project, not certified industrial safety software.

## Run the whole project with Docker

Follow these steps on a new Windows machine. Docker Desktop includes Docker
Compose; you do not need to install .NET, Node.js, npm, or PostgreSQL on the
host.

1. Install Docker Desktop from
   [docker.com](https://www.docker.com/products/docker-desktop/), then open it
   and wait until Docker reports that its engine is running.
2. Get the project from
   [GitHub](https://github.com/adib-ridoy/Factory_Traffic_System):
   - **No Git installed:** On the GitHub page, click **Code** → **Download ZIP**,
     then extract the ZIP using Windows File Explorer.
   - **Git already installed:** Open PowerShell and run:

     ```powershell
     git clone https://github.com/adib-ridoy/Factory_Traffic_System.git
     ```

3. Open PowerShell in the downloaded or cloned project’s **root folder**. This
   is the folder containing `docker-compose.yml`, `README.md`, `src`, and
   `frontend`—not the `src` or `frontend` subfolder. If needed, navigate there
   (replace the example with the folder where you extracted or cloned it; a
   downloaded ZIP may have `-main` at the end of its folder name):

   ```powershell
   Set-Location "C:\path\to\Factory_Traffic_System"
   ```

   Confirm you are in the right folder:

   ```powershell
   Test-Path .\docker-compose.yml
   ```

   It should return `True`.
4. Start all services from that project root:

   ```powershell
   docker compose up
   ```

   On the first run, Compose downloads and builds the images, starts
   PostgreSQL, waits for it to be ready, applies EF Core migrations, and starts
   the API and operator console. Leave this terminal open while using the app.
5. Open the console and API in your browser:

   - Operator console: <http://localhost:5173>
   - API: <http://localhost:5289>
   - OpenAPI document: <http://localhost:5289/openapi/v1.json>

6. To stop the services, press **Ctrl+C** in the terminal running Compose. You
   can also run `docker compose down` from the project root. The database is
   stored in the `postgres_data` Docker volume and is preserved when containers
   stop. To rebuild after source changes, use `docker compose up --build`.

The Compose file has development-only database credentials so a fresh local
setup works without configuration. For a different local password, set
`POSTGRES_PASSWORD` in the environment before the first start; the database
and API use the same value:

```powershell
$env:POSTGRES_PASSWORD = "choose-a-local-password"
docker compose up
```

Changing the password after the database volume has been initialized does not
change the existing PostgreSQL user's password. Do not use the example
credentials or this development Compose setup for a public or production
deployment. To delete the database and all its persisted data, run
`docker compose down --volumes`.

## Run without Docker (optional)

For local development without containers, install the .NET 10 SDK, Node.js/npm,
PostgreSQL, and EF Core 10 `dotnet-ef`. Create a database and configure its
connection string with user-secrets:

```powershell
dotnet user-secrets set "ConnectionStrings:FactoryTraffic" "Host=localhost;Database=factory_traffic_dev;Username=postgres;Password=<your-password>" --project src\FactoryTraffic.Api\FactoryTraffic.Api.csproj
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet ef database update --project src\FactoryTraffic.Infrastructure\FactoryTraffic.Infrastructure.csproj --startup-project src\FactoryTraffic.Api\FactoryTraffic.Api.csproj
dotnet run --project src\FactoryTraffic.Api\FactoryTraffic.Api.csproj --launch-profile http
```

In another terminal, run the React/Vite development server:

```powershell
Set-Location frontend
npm.cmd ci
npm.cmd run dev
```

Vite normally serves the console at `http://localhost:5173` and proxies `/api`
to `http://localhost:5289`. Set `VITE_API_PROXY_TARGET` to change the API URL.

The console shows desired controller signals separately from confirmed actual
signals. New junctions begin with a pending all-red controller command; use the
controller simulator to acknowledge it before expecting confirmed actual
signals.

## Architecture

- `src/FactoryTraffic.Domain` contains junction configuration, queue demand,
  scheduling, commands, and the safety state machine.
- `src/FactoryTraffic.Infrastructure` contains EF Core persistence and
  PostgreSQL migrations.
- `src/FactoryTraffic.Api` contains MVC endpoints, runtime coordination,
  background workers, and controller simulation.
- `frontend` contains the React/Vite operator console.
- `tests/FactoryTraffic.Domain.Tests` covers domain rules and
  `tests/FactoryTraffic.Api.Tests` covers API and persistence behavior.

### Concurrency

Within an API process, state changes are serialized by a per-junction lock. For
cross-process writes, PostgreSQL transactions acquire a row-level lock on the
junction state. Queue changes, event/sequence checks, state changes, and related
audit entries are committed atomically. See [CONCURRENCY.md](./CONCURRENCY.md)
for transaction details and the important multi-instance runtime-cache
limitation: use a single API instance unless that cache is replaced or
synchronized.

## Scheduling and safety state machine

Clients submit commands such as `MANUAL_GREEN_REQUEST`; they cannot set raw
signal colors. Each movement-group change follows the controller-confirmed
sequence **GREEN → YELLOW (5 seconds) → ALL_RED (2 seconds) → GREEN**. The
background transition worker advances persisted deadlines; HTTP handlers do
not sleep or skip clearance. Conflicting movement groups cannot be green
together.

Eligible groups are scored as:

```text
10 × queueCount + priorityPoints + floor(waitSeconds / 5) + starvationBonus
```

Priority points are Emergency=1000, Truck=100, Forklift=50, and
EmployeeVehicle=0. Emergency demand preempts non-emergency demand while still
respecting clearance. At 60 seconds, starvation protection ranks a waiting
non-emergency group above non-starved non-emergency groups. Ties are resolved
by oldest waiting vehicle, then configured direction order, then configured
movement-group order. Accepted arrival and clearance telemetry triggers this
scheduler in automatic mode; clearing the last queue does not degrade the
junction. Each newly requested controller plan allows 30 seconds for an ACK in
the local simulator. See [CONTROL_POLICY.md](./CONTROL_POLICY.md) for manual
override, emergency arbitration, and controller-failure behavior.

## Crash recovery

Persisted phase and deadline data are not treated as proof of the controller's
current signals after a restart. Recovery requests all-red, marks actual signals
unknown, waits for controller confirmation, and then completes a fresh
two-second all-red clearance before commanding a movement. See the
[restart recovery protocol](./README.md#restart-recovery).

## API examples

The [HTTP request collection](./src/FactoryTraffic.Api/FactoryTraffic.http)
contains examples for junction creation and state, telemetry arrival/clearance,
duplicate and stale events, manual/automatic commands, controller responses,
and filtered audit history. The primary UI flow is also available in the
[operator console](./frontend/README.md).

## Verify the project

Run these commands from the repository root (the API tests use the configured
local PostgreSQL connection):

```powershell
dotnet test FactoryTrafficSystem.slnx
dotnet build FactoryTrafficSystem.slnx --no-restore
Push-Location frontend
npm.cmd run build
npm.cmd run lint
Pop-Location
```

To confirm migrations are applied, run the `dotnet ef database update` command
above. The API tests exercise persisted telemetry, junction commands,
controller acknowledgements, history, dashboard data, recovery, and concurrent
updates. The frontend build and lint validate the console; run the API and Vite
steps above to manually verify dashboard loading and operator flows.

## Assumptions, status, and next steps

Current assumptions and limitations:

- The controller is simulated by `POST /api/controller/ack`; no physical PLC,
  sensor, or controller adapter is included.
- The project assumes configured directions and movement groups accurately
  describe the junction's conflict rules.
- One API instance is recommended. Database writes serialize across instances,
  but the in-memory runtime cache is not synchronized for cross-instance reads
  or newly registered junctions.
- Authentication/authorization, production deployment hardening, and
  independent safety certification are not implemented.
- The operator console has build/lint verification and API integration tests;
  it does not yet have a dedicated automated browser end-to-end suite.

Implemented: domain scheduling and safety transitions, telemetry ingestion,
PostgreSQL persistence and audit history, controller simulation, restart
recovery, concurrency protection, and the React operator console.

Recommended next steps before any real-world deployment: integrate and validate
a hardware controller adapter, synchronize runtime state for multi-instance
operation if needed, add authentication and authorization, add browser
end-to-end coverage, and perform a formal safety and operational review.

## AI and tool usage

AI assistance (Copilot SDK in VS Code) was used to implement and document this
project and to help run builds, tests, and local UI checks. Verification
commands are listed above; review generated changes and repeat these checks
before deployment. No real controller or industrial hardware was exercised.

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
