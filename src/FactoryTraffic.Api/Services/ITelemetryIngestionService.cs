using FactoryTraffic.Domain.Telemetry;

namespace FactoryTraffic.Api.Services;

public interface ITelemetryIngestionService
{
    Task<TelemetryIngestionResult> IngestAsync(
        VehicleTelemetryEvent telemetryEvent,
        CancellationToken cancellationToken);
}
