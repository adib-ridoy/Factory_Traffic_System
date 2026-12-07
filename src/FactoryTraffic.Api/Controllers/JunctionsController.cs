using FactoryTraffic.Api.Contracts;
using FactoryTraffic.Api.Services;
using FactoryTraffic.Domain.Configuration;
using FactoryTraffic.Domain.State;
using Microsoft.AspNetCore.Mvc;

namespace FactoryTraffic.Api.Controllers;

[ApiController]
[Route("api/junctions")]
public sealed class JunctionsController(
    IJunctionRuntimeStore runtimeStore,
    IJunctionDashboardService dashboardService) : ControllerBase
{
    /// <summary>Returns every configured junction with its runtime state and queues.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<JunctionDashboardResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<JunctionDashboardResponse>>> GetAll(
        CancellationToken cancellationToken)
    {
        var junctions = await dashboardService.GetAllAsync(cancellationToken);
        return Ok(junctions);
    }

    /// <summary>Registers a junction using its configured directions and movement groups.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(JunctionRuntimeResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<JunctionRuntimeResponse>> Create(
        CreateJunctionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.MovementGroups.Any(group => group is null))
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid junction configuration",
                detail: "Movement groups cannot contain null values.");
        }

        JunctionConfiguration configuration;
        try
        {
            configuration = new JunctionConfiguration(
                request.Id,
                request.Name,
                request.Directions,
                request.MovementGroups.Select(group => new MovementGroup(
                    group.Id,
                    group.Name,
                    group.Directions,
                    group.ConflictsWithGroupIds)));
        }
        catch (ArgumentException exception)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid junction configuration",
                detail: exception.Message);
        }

        if (!await runtimeStore.TryRegisterAsync(
                configuration,
                DateTimeOffset.UtcNow,
                cancellationToken))
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Junction already exists",
                detail: $"Junction '{configuration.Id}' is already registered.");
        }

        var state = runtimeStore.Find(configuration.Id)!;
        return CreatedAtAction(
            nameof(GetById),
            new { junctionId = configuration.Id },
            ToResponse(state));
    }

    /// <summary>Returns the current desired and actual state for a registered junction.</summary>
    [HttpGet("{junctionId}")]
    [ProducesResponseType(typeof(JunctionRuntimeResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<JunctionRuntimeResponse> GetById(
        string junctionId,
        CancellationToken cancellationToken)
    {
        var state = runtimeStore.Find(junctionId);
        return state is null
            ? Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Junction not found",
                detail: $"Junction '{junctionId}' is not registered.")
            : Ok(ToResponse(state));
    }

    private static JunctionRuntimeResponse ToResponse(JunctionRuntimeState state) => new(
        state.JunctionId,
        state.Mode,
        state.CurrentPhase,
        state.ActiveMovementGroupId,
        state.PendingMovementGroupId,
        state.DesiredSignals.Signals,
        state.ActualSignals.Signals?.Signals,
        state.ControllerStatus,
        state.TransitionDeadlineAt,
        state.ManualOverrideExpiresAt,
        state.PendingControllerCommandId);
}
