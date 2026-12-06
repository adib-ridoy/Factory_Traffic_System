using System.ComponentModel.DataAnnotations;
using FactoryTraffic.Api.Contracts;
using FactoryTraffic.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace FactoryTraffic.Api.Controllers;

/// <summary>Queries the append-only audit history for a junction.</summary>
[ApiController]
[Route("api/junctions/{junctionId}/history")]
public sealed class JunctionHistoryController(IAuditHistoryService historyService) : ControllerBase
{
    /// <summary>Returns recent audit records with optional event type, direction, mode, and time filters.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<AuditEntryResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<AuditEntryResponse>>> GetHistory(
        string junctionId,
        [FromQuery, StringLength(64)] string? eventType,
        [FromQuery, StringLength(32)] string? direction,
        [FromQuery, StringLength(32)] string? mode,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery, Range(1, 500)] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (from is not null && to is not null && from > to)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid history range",
                detail: "The 'from' timestamp must be earlier than or equal to 'to'.");
        }

        var history = await historyService.GetHistoryAsync(
            junctionId,
            eventType,
            direction,
            mode,
            from,
            to,
            limit,
            cancellationToken);
        return history is null
            ? Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Junction not found",
                detail: $"Junction '{junctionId}' does not exist.")
            : Ok(history);
    }
}
