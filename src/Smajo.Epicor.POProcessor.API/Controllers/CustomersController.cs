using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Smajo.Epicor.POProcessor.Application.Customers;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Identity;

namespace Smajo.Epicor.POProcessor.API.Controllers;

/// <summary>
/// Customer master and identification mappings (Phase 1G-1). Every role can read (customer selection for manual
/// assignment); only Administrators change customers and mappings. Changes are audited. Customers are deactivated,
/// never deleted.
/// </summary>
[ApiController]
[Route("api/customers")]
[Produces("application/json")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class CustomersController : ControllerBase
{
    private readonly CustomerAdministrationService _customers;

    public CustomersController(CustomerAdministrationService customers)
    {
        _customers = customers;
    }

    /// <summary>Customers by name (search in name, code and Epicor customer id); inactive only with <c>includeInactive</c>.</summary>
    [HttpGet]
    [Authorize(Policy = Permissions.DocumentsRead)]
    [ProducesResponseType<PagedResult<CustomerSummary>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<CustomerSummary>>> List(
        [FromQuery] string? search,
        [FromQuery] bool includeInactive = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default) =>
        Ok(await _customers.SearchAsync(search, includeInactive, page, pageSize, cancellationToken));

    /// <summary>A customer with its identification mappings.</summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = Permissions.DocumentsRead)]
    [ProducesResponseType<CustomerDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CustomerDetail>> Get(Guid id, CancellationToken cancellationToken) =>
        WithETag(await _customers.GetAsync(id, cancellationToken));

    /// <summary>Creates a customer (<c>code</c> unique; 409 when it exists).</summary>
    [HttpPost]
    [Authorize(Policy = Permissions.CustomersManage)]
    [Consumes("application/json")]
    [ProducesResponseType<CustomerDetail>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CustomerDetail>> Create([FromBody] CustomerInput request, CancellationToken cancellationToken)
    {
        var customer = await _customers.CreateAsync(request, cancellationToken);
        Response.Headers.ETag = customer.ETag;
        return CreatedAtAction(nameof(Get), new { id = customer.Id }, customer);
    }

    /// <summary>Updates name, active flag and Epicor reference. Optional <c>If-Match</c> (412 when changed meanwhile).</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Permissions.CustomersManage)]
    [Consumes("application/json")]
    [ProducesResponseType<CustomerDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    public async Task<ActionResult<CustomerDetail>> Update(Guid id, [FromBody] CustomerUpdate request, CancellationToken cancellationToken) =>
        WithETag(await _customers.UpdateAsync(id, ExpectedVersion(), request, cancellationToken));

    /// <summary>Adds an identification mapping (a header or party field, match type and value).</summary>
    [HttpPost("{id:guid}/mappings")]
    [Authorize(Policy = Permissions.CustomersManage)]
    [Consumes("application/json")]
    [ProducesResponseType<CustomerDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CustomerDetail>> AddMapping(Guid id, [FromBody] CustomerMappingInput request, CancellationToken cancellationToken) =>
        WithETag(await _customers.AddMappingAsync(id, request, cancellationToken));

    /// <summary>Changes priority or enables/disables a mapping.</summary>
    [HttpPut("{id:guid}/mappings/{mappingId:guid}")]
    [Authorize(Policy = Permissions.CustomersManage)]
    [Consumes("application/json")]
    [ProducesResponseType<CustomerDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CustomerDetail>> UpdateMapping(Guid id, Guid mappingId, [FromBody] CustomerMappingUpdate request, CancellationToken cancellationToken) =>
        WithETag(await _customers.UpdateMappingAsync(id, mappingId, request, cancellationToken));

    private ActionResult<CustomerDetail> WithETag(CustomerDetail customer)
    {
        Response.Headers.ETag = customer.ETag;
        return Ok(customer);
    }

    private uint? ExpectedVersion()
    {
        var header = Request.Headers.IfMatch.ToString().Trim();
        if (header.Length == 0)
        {
            return null;
        }

        return uint.TryParse(header.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version
            : throw new ConcurrencyConflictException();
    }
}
