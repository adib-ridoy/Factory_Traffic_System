# Factory Traffic Operator Console

The React console monitors junction state and queues from `GET /api/junctions`.
It polls every two seconds and provides telemetry, manual control, controller
simulation, junction creation, and a concurrent stress test.

## Run locally

1. Start PostgreSQL and the API from the repository root:

   ```powershell
   dotnet run --project src\FactoryTraffic.Api\FactoryTraffic.Api.csproj --launch-profile http
   ```

   The API listens at `http://localhost:5289`.

2. In `frontend`, install dependencies if needed and start Vite:

   ```powershell
   npm install
   npm run dev
   ```

   Open the local URL printed by Vite. Its `/api` proxy forwards requests to
   `http://localhost:5289`, so browser CORS configuration is not required.

3. If the API uses a different address, set `VITE_API_PROXY_TARGET` before
   starting Vite.

## Verify

```powershell
npm run build
npm run lint
```

The dashboard displays desired signals separately from controller-confirmed
actual signals. A newly created junction starts with an unconfirmed all-red
controller command; submit a controller `ACK` from the console to confirm it.
