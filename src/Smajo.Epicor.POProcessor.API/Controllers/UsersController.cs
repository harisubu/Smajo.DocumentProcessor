using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Smajo.Epicor.POProcessor.API.Contracts;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Identity;

namespace Smajo.Epicor.POProcessor.API.Controllers;

/// <summary>
/// User and role administration (Administrator only). Responses carry an <c>ETag</c> with the user's version; send it
/// as <c>If-Match</c> on changes to detect concurrent edits (412 on mismatch). Without If-Match the change applies to
/// the current version.
/// </summary>
[ApiController]
[Route("api/users")]
[Produces("application/json")]
[Authorize(Policy = Permissions.UsersManage)]
public sealed class UsersController : ControllerBase
{
    private readonly UserAdministrationService _administration;

    public UsersController(UserAdministrationService administration)
    {
        _administration = administration;
    }

    /// <summary>Lists users (paged, sorted by user name).</summary>
    [HttpGet]
    [ProducesResponseType<PagedResponse<UserResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResponse<UserResponse>>> List(
        [FromQuery] string? text, [FromQuery] bool? isActive, [FromQuery] string? role,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
    {
        var result = await _administration.SearchAsync(new UserSearch(text, isActive, role, page, pageSize), cancellationToken);
        return Ok(new PagedResponse<UserResponse>(result.Items.Select(UserResponse.From).ToList(), result.Page, result.PageSize, result.TotalCount));
    }

    /// <summary>One user.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserResponse>> Get(Guid id, CancellationToken cancellationToken) =>
        WithETag(await _administration.GetAsync(id, cancellationToken));

    /// <summary>Creates a user with the given roles (Viewer when none are given).</summary>
    [HttpPost]
    [ProducesResponseType<UserResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserResponse>> Create(CreateUserRequest request, CancellationToken cancellationToken)
    {
        var user = await _administration.CreateAsync(request.UserName, request.Email, request.DisplayName, request.Password, request.Roles, cancellationToken);
        SetETag(user);
        return CreatedAtAction(nameof(Get), new { id = user.Id }, UserResponse.From(user));
    }

    /// <summary>Replaces the user's roles. Ends the user's sessions.</summary>
    [HttpPut("{id:guid}/roles")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    public async Task<ActionResult<UserResponse>> SetRoles(Guid id, SetRolesRequest request, CancellationToken cancellationToken) =>
        WithETag(await _administration.SetRolesAsync(id, request.Roles, ExpectedVersion(), cancellationToken));

    /// <summary>Deactivates the account and ends its sessions.</summary>
    [HttpPost("{id:guid}/deactivate")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    public async Task<ActionResult<UserResponse>> Deactivate(Guid id, CancellationToken cancellationToken) =>
        WithETag(await _administration.SetActiveAsync(id, isActive: false, ExpectedVersion(), cancellationToken));

    /// <summary>Reactivates the account and clears a lockout.</summary>
    [HttpPost("{id:guid}/activate")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    public async Task<ActionResult<UserResponse>> Activate(Guid id, CancellationToken cancellationToken) =>
        WithETag(await _administration.SetActiveAsync(id, isActive: true, ExpectedVersion(), cancellationToken));

    /// <summary>The roles and the permissions each grants.</summary>
    [HttpGet("/api/roles")]
    [ProducesResponseType<IReadOnlyList<RoleResponse>>(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<RoleResponse>> Roles() =>
        Ok(UserAdministrationService.RoleNames.Select(role => new RoleResponse(role, Permissions.ForRoles([role]))).ToList());

    /// <summary>Parses <c>If-Match: "123"</c>; a malformed value can never match.</summary>
    private uint? ExpectedVersion()
    {
        var header = Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        return uint.TryParse(header.Trim().Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version
            : throw new ConcurrencyConflictException();
    }

    private ActionResult<UserResponse> WithETag(UserSummary user)
    {
        SetETag(user);
        return Ok(UserResponse.From(user));
    }

    private void SetETag(UserSummary user) =>
        Response.Headers.ETag = $"\"{user.Version.ToString(CultureInfo.InvariantCulture)}\"";
}
