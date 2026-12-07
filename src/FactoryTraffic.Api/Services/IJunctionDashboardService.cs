using FactoryTraffic.Api.Contracts;

namespace FactoryTraffic.Api.Services;

public interface IJunctionDashboardService
{
    Task<IReadOnlyList<JunctionDashboardResponse>> GetAllAsync(
        CancellationToken cancellationToken);
}
