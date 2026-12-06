using System.Text.Json;
using FactoryTraffic.Api.Contracts;
using FactoryTraffic.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FactoryTraffic.Api.Services;

public sealed class AuditHistoryService(FactoryTrafficDbContext dbContext) : IAuditHistoryService
{
    public async Task<IReadOnlyList<AuditEntryResponse>?> GetHistoryAsync(
        string junctionId,
        string? eventType,
        string? direction,
        string? mode,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int limit,
        CancellationToken cancellationToken)
    {
        if (!await dbContext.Junctions
                .AsNoTracking()
                .AnyAsync(junction => junction.Id == junctionId, cancellationToken))
        {
            return null;
        }

        var query = dbContext.AuditEntries
            .AsNoTracking()
            .Where(entry => entry.JunctionId == junctionId);

        if (!string.IsNullOrWhiteSpace(eventType))
        {
            var filter = eventType.Trim().ToUpperInvariant();
            query = query.Where(entry => entry.EventType.ToUpper() == filter);
        }

        if (!string.IsNullOrWhiteSpace(direction))
        {
            var filter = direction.Trim().ToUpperInvariant();
            query = query.Where(entry =>
                entry.Direction != null && entry.Direction.ToUpper() == filter);
        }

        if (!string.IsNullOrWhiteSpace(mode))
        {
            var filter = mode.Trim().ToUpperInvariant();
            query = query.Where(entry =>
                entry.Mode != null && entry.Mode.ToUpper() == filter);
        }

        if (from is not null)
        {
            query = query.Where(entry => entry.OccurredAt >= from.Value);
        }

        if (to is not null)
        {
            query = query.Where(entry => entry.OccurredAt <= to.Value);
        }

        var entries = await query
            .OrderByDescending(entry => entry.OccurredAt)
            .ThenByDescending(entry => entry.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

        return entries.Select(entry => new AuditEntryResponse(
            entry.Id,
            entry.JunctionId,
            entry.EventType,
            entry.Direction,
            entry.Mode,
            JsonSerializer.Deserialize<JsonElement>(entry.DetailsJson),
            entry.OccurredAt)).ToArray();
    }
}
