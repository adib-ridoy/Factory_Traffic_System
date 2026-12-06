using FactoryTraffic.Api.Contracts;

namespace FactoryTraffic.Api.Services;

public interface IAuditHistoryService
{
    Task<IReadOnlyList<AuditEntryResponse>?> GetHistoryAsync(
        string junctionId,
        string? eventType,
        string? direction,
        string? mode,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int limit,
        CancellationToken cancellationToken);
}
