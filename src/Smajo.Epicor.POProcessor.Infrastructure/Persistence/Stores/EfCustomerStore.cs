using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Smajo.Epicor.POProcessor.Application.Customers;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Stores;

/// <summary>EF Core implementation of <see cref="ICustomerStore"/>.</summary>
internal sealed class EfCustomerStore : ICustomerStore
{
    private readonly POProcessorDbContext _context;

    public EfCustomerStore(POProcessorDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<CustomerSummary>> SearchAsync(string? search, bool includeInactive, int page, int pageSize, CancellationToken cancellationToken)
    {
        var customers = _context.Customers.AsNoTracking();
        if (!includeInactive)
        {
            customers = customers.Where(customer => customer.IsActive);
        }

        if (search is not null)
        {
            var pattern = "%" + search.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            customers = customers.Where(customer => EF.Functions.ILike(customer.Name, pattern, "\\") || EF.Functions.ILike(customer.Code, pattern, "\\")
                || (customer.EpicorCustId != null && EF.Functions.ILike(customer.EpicorCustId, pattern, "\\")));
        }

        var total = await customers.CountAsync(cancellationToken);
        var items = await customers.OrderBy(customer => customer.Name).ThenBy(customer => customer.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(customer => new
            {
                customer.Id,
                customer.Code,
                customer.Name,
                customer.IsActive,
                customer.EpicorCompany,
                customer.EpicorCustId,
                customer.EpicorCustNum,
                customer.Version,
                MappingCount = _context.CustomerIdentificationMappings.Count(mapping => mapping.CustomerId == customer.Id),
                DocumentCount = _context.Documents.Count(document => document.CustomerId == customer.Id),
            })
            .ToListAsync(cancellationToken);
        return new PagedResult<CustomerSummary>(
            items.Select(item => new CustomerSummary(
                item.Id, item.Code, item.Name, item.IsActive, item.EpicorCompany, item.EpicorCustId, item.EpicorCustNum,
                item.MappingCount, item.DocumentCount, ETag(item.Version))).ToList(),
            page,
            pageSize,
            total);
    }

    public async Task<CustomerDetail?> GetAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var customer = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(item => item.Id == customerId, cancellationToken);
        if (customer is null)
        {
            return null;
        }

        var mappings = await _context.CustomerIdentificationMappings.AsNoTracking()
            .Where(mapping => mapping.CustomerId == customerId)
            .OrderBy(mapping => mapping.Priority).ThenBy(mapping => mapping.CreatedAt)
            .Select(mapping => new CustomerMappingView(
                mapping.Id, mapping.SourceField, mapping.MatchType, mapping.MatchValue, mapping.NormalizedMatchValue, mapping.Priority, mapping.IsEnabled, mapping.CreatedAt))
            .ToListAsync(cancellationToken);
        return new CustomerDetail(
            customer.Id, customer.Code, customer.Name, customer.IsActive, customer.EpicorCompany, customer.EpicorCustId, customer.EpicorCustNum,
            customer.CreatedAt, customer.UpdatedAt, mappings, ETag(customer.Version));
    }

    public void Add(NewCustomer customer) =>
        _context.Customers.Add(new CustomerEntity
        {
            Id = customer.Id,
            Code = customer.Code,
            Name = customer.Name,
            IsActive = true,
            EpicorCompany = customer.EpicorCompany,
            EpicorCustId = customer.EpicorCustId,
            EpicorCustNum = customer.EpicorCustNum,
            CreatedAt = customer.CreatedAt,
            CreatedBy = customer.CreatedBy,
        });

    public async Task<bool> StageUpdateAsync(Guid customerId, uint? expectedVersion, CustomerUpdate update, Guid updatedBy, DateTimeOffset updatedAt, CancellationToken cancellationToken)
    {
        var customer = await _context.Customers.FirstOrDefaultAsync(item => item.Id == customerId, cancellationToken);
        if (customer is null)
        {
            return false;
        }

        if (expectedVersion is { } version)
        {
            _context.Entry(customer).Property(item => item.Version).OriginalValue = version;
        }

        customer.Name = update.Name!;
        customer.IsActive = update.IsActive;
        customer.EpicorCompany = update.EpicorCompany;
        customer.EpicorCustId = update.EpicorCustId;
        customer.EpicorCustNum = update.EpicorCustNum;
        customer.UpdatedAt = updatedAt;
        customer.UpdatedBy = updatedBy;
        return true;
    }

    public void AddMapping(NewCustomerMapping mapping) =>
        _context.CustomerIdentificationMappings.Add(new CustomerIdentificationMappingEntity
        {
            Id = mapping.Id,
            CustomerId = mapping.CustomerId,
            SourceField = mapping.SourceField,
            MatchType = mapping.MatchType,
            MatchValue = mapping.MatchValue,
            NormalizedMatchValue = mapping.NormalizedMatchValue,
            Priority = mapping.Priority,
            IsEnabled = mapping.IsEnabled,
            CreatedAt = mapping.CreatedAt,
            CreatedBy = mapping.CreatedBy,
        });

    public async Task<bool> StageMappingUpdateAsync(Guid customerId, Guid mappingId, CustomerMappingUpdate update, CancellationToken cancellationToken)
    {
        var mapping = await _context.CustomerIdentificationMappings.FirstOrDefaultAsync(item => item.Id == mappingId && item.CustomerId == customerId, cancellationToken);
        if (mapping is null)
        {
            return false;
        }

        mapping.Priority = update.Priority;
        mapping.IsEnabled = update.IsEnabled;
        return true;
    }

    private static string ETag(uint version) => string.Create(CultureInfo.InvariantCulture, $"\"{version}\"");
}
