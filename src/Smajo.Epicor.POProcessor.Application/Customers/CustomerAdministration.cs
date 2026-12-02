using System.Globalization;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Documents.Processing;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.Customers;

// Phase 1G-1: the customer master (our customers: the buyers on incoming POs) and the identification mappings that
// say which extracted field identifies a customer. Customers are deactivated, never deleted (documents refer to them).

public sealed record CustomerSummary(
    Guid Id,
    string Code,
    string Name,
    bool IsActive,
    string? EpicorCompany,
    string? EpicorCustId,
    int? EpicorCustNum,
    int MappingCount,
    int DocumentCount,
    string ETag);

public sealed record CustomerMappingView(
    Guid Id,
    string SourceField,
    CustomerMatchType MatchType,
    string MatchValue,
    string NormalizedMatchValue,
    int Priority,
    bool IsEnabled,
    DateTimeOffset CreatedAt);

public sealed record CustomerDetail(
    Guid Id,
    string Code,
    string Name,
    bool IsActive,
    string? EpicorCompany,
    string? EpicorCustId,
    int? EpicorCustNum,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    IReadOnlyList<CustomerMappingView> Mappings,
    string ETag);

/// <summary>New customer. <c>Code</c> is the unique business code and cannot be changed later.</summary>
public sealed record CustomerInput(string? Code, string? Name, string? EpicorCompany, string? EpicorCustId, int? EpicorCustNum);

public sealed record CustomerUpdate(string? Name, bool IsActive, string? EpicorCompany, string? EpicorCustId, int? EpicorCustNum);

/// <summary>
/// A mapping: when the extracted <c>SourceField</c> (a header or party field such as <c>buyer.name</c> or
/// <c>buyer.taxRegistrationId</c>) matches <c>MatchValue</c> by <c>MatchType</c>, the document belongs to the customer.
/// </summary>
public sealed record CustomerMappingInput(string? SourceField, CustomerMatchType MatchType, string? MatchValue, int Priority, bool IsEnabled = true);

/// <summary>Changes of an existing mapping; to change the value, add a new mapping and disable the old one.</summary>
public sealed record CustomerMappingUpdate(int Priority, bool IsEnabled);

public sealed record NewCustomer(Guid Id, string Code, string Name, string? EpicorCompany, string? EpicorCustId, int? EpicorCustNum, DateTimeOffset CreatedAt, Guid CreatedBy);

public sealed record NewCustomerMapping(
    Guid Id,
    Guid CustomerId,
    string SourceField,
    CustomerMatchType MatchType,
    string MatchValue,
    string NormalizedMatchValue,
    int Priority,
    bool IsEnabled,
    DateTimeOffset CreatedAt,
    Guid CreatedBy);

public interface ICustomerStore
{
    Task<PagedResult<CustomerSummary>> SearchAsync(string? search, bool includeInactive, int page, int pageSize, CancellationToken cancellationToken);

    Task<CustomerDetail?> GetAsync(Guid customerId, CancellationToken cancellationToken);

    void Add(NewCustomer customer);

    /// <summary>Stages the update; false when the customer does not exist. The version is checked on commit.</summary>
    Task<bool> StageUpdateAsync(Guid customerId, uint? expectedVersion, CustomerUpdate update, Guid updatedBy, DateTimeOffset updatedAt, CancellationToken cancellationToken);

    void AddMapping(NewCustomerMapping mapping);

    /// <summary>Stages the mapping change; false when the mapping does not belong to the customer.</summary>
    Task<bool> StageMappingUpdateAsync(Guid customerId, Guid mappingId, CustomerMappingUpdate update, CancellationToken cancellationToken);
}

/// <summary>Customer master and identification mappings (read: every role; changes: Administrator, audited).</summary>
public sealed class CustomerAdministrationService
{
    public const int MaxPageSize = 200;

    private readonly ICustomerStore _store;
    private readonly IAuditWriter _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;

    public CustomerAdministrationService(ICustomerStore store, IAuditWriter audit, IUnitOfWork unitOfWork, ICurrentUser currentUser, TimeProvider timeProvider)
    {
        _store = store;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    public Task<PagedResult<CustomerSummary>> SearchAsync(string? search, bool includeInactive, int page, int pageSize, CancellationToken cancellationToken)
    {
        if (page < 1 || pageSize is < 1 or > MaxPageSize)
        {
            throw new InvalidRequestException($"page must be 1 or greater and pageSize between 1 and {MaxPageSize}.");
        }

        return _store.SearchAsync(string.IsNullOrWhiteSpace(search) ? null : search.Trim(), includeInactive, page, pageSize, cancellationToken);
    }

    public async Task<CustomerDetail> GetAsync(Guid customerId, CancellationToken cancellationToken) =>
        await _store.GetAsync(customerId, cancellationToken) ?? throw new NotFoundException("The customer does not exist.");

    public async Task<CustomerDetail> CreateAsync(CustomerInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var code = Required(input.Code, "code", 50);
        var name = Required(input.Name, "name", 300);
        var now = _timeProvider.GetUtcNow();
        var id = Guid.CreateVersion7();
        _store.Add(new NewCustomer(id, code, name, Optional(input.EpicorCompany, 50), Optional(input.EpicorCustId, 50), input.EpicorCustNum, now, _currentUser.UserId));
        Audit("Customer.Created", id, now, new { Code = code, Name = name, input.EpicorCompany, input.EpicorCustId, input.EpicorCustNum });
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<CustomerDetail> UpdateAsync(Guid customerId, uint? expectedVersion, CustomerUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        var normalized = update with
        {
            Name = Required(update.Name, "name", 300),
            EpicorCompany = Optional(update.EpicorCompany, 50),
            EpicorCustId = Optional(update.EpicorCustId, 50),
        };
        var now = _timeProvider.GetUtcNow();
        if (!await _store.StageUpdateAsync(customerId, expectedVersion, normalized, _currentUser.UserId, now, cancellationToken))
        {
            throw new NotFoundException("The customer does not exist.");
        }

        Audit("Customer.Updated", customerId, now, normalized);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await GetAsync(customerId, cancellationToken);
    }

    public async Task<CustomerDetail> AddMappingAsync(Guid customerId, CustomerMappingInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        _ = await GetAsync(customerId, cancellationToken);
        var sourceField = Required(input.SourceField, "sourceField", 200);
        if (!FieldPath.TryParse(sourceField, out var field) || field.LineIndex is not null)
        {
            throw new InvalidRequestException($"'{sourceField}' is not a header or party field (for example buyer.name).");
        }

        if (!Enum.IsDefined(input.MatchType))
        {
            throw new InvalidRequestException("matchType is not valid.");
        }

        var value = Required(input.MatchValue, "matchValue", 500);
        var normalizedValue = CustomerMatcher.Normalize(value, input.MatchType);
        if (string.IsNullOrWhiteSpace(normalizedValue))
        {
            throw new InvalidRequestException("matchValue is empty after normalisation.");
        }

        var now = _timeProvider.GetUtcNow();
        var mappingId = Guid.CreateVersion7();
        _store.AddMapping(new NewCustomerMapping(mappingId, customerId, field.Value, input.MatchType, value, normalizedValue, input.Priority, input.IsEnabled, now, _currentUser.UserId));
        Audit("CustomerMapping.Added", customerId, now, new { MappingId = mappingId, SourceField = field.Value, input.MatchType, MatchValue = value, input.Priority, input.IsEnabled });
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await GetAsync(customerId, cancellationToken);
    }

    public async Task<CustomerDetail> UpdateMappingAsync(Guid customerId, Guid mappingId, CustomerMappingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (!await _store.StageMappingUpdateAsync(customerId, mappingId, update, cancellationToken))
        {
            throw new NotFoundException("The mapping does not exist.");
        }

        Audit("CustomerMapping.Updated", customerId, _timeProvider.GetUtcNow(), new { MappingId = mappingId, update.Priority, update.IsEnabled });
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await GetAsync(customerId, cancellationToken);
    }

    private void Audit(string eventType, Guid customerId, DateTimeOffset at, object data) =>
        _audit.Add(new AuditEntry(eventType, "Customer", customerId.ToString(), AuditActor.ForUser(_currentUser.UserId, _currentUser.Roles), at, _currentUser.CorrelationId, data));

    private static string Required(string? value, string name, int maxLength) =>
        Optional(value, maxLength, name) ?? throw new InvalidRequestException($"{name} is required.");

    private static string? Optional(string? value, int maxLength, string name = "value")
    {
        var trimmed = value?.Trim();
        if (trimmed is { Length: > 0 } && trimmed.Length > maxLength)
        {
            throw new InvalidRequestException(string.Create(CultureInfo.InvariantCulture, $"{name} must not exceed {maxLength} characters."));
        }

        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
