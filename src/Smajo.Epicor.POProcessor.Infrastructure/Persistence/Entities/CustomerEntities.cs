using Smajo.Epicor.POProcessor.Domain.Customers;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

/// <summary>
/// A customer of our organisation (table <c>customers</c>): the buyer on incoming purchase orders. Carries the
/// reference to the Epicor customer record that Sales Orders are created for.
/// </summary>
public sealed class CustomerEntity
{
    public Guid Id { get; set; }

    /// <summary>Local, unique customer code.</summary>
    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    /// <summary>Epicor company, when several are used.</summary>
    public string? EpicorCompany { get; set; }

    /// <summary>Epicor Customer ID (the user-facing key).</summary>
    public string? EpicorCustId { get; set; }

    /// <summary>Epicor internal customer number, when known or resolved by the integration.</summary>
    public int? EpicorCustNum { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid? CreatedBy { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }

    public uint Version { get; set; }
}

/// <summary>
/// Configurable rule that identifies a customer from an extracted field (table <c>customer_identification_mappings</c>),
/// for example <c>buyer.externalId</c> equal to a value. No field is hard-coded.
/// </summary>
public sealed class CustomerIdentificationMappingEntity
{
    public Guid Id { get; set; }

    public Guid CustomerId { get; set; }

    /// <summary>A field path of the purchase-order field catalogue, for example <c>buyer.externalId</c> or <c>buyer.name</c>.</summary>
    public string SourceField { get; set; } = string.Empty;

    public CustomerMatchType MatchType { get; set; }

    /// <summary>The value as entered by the administrator.</summary>
    public string MatchValue { get; set; } = string.Empty;

    /// <summary><see cref="MatchValue"/> normalised according to <see cref="MatchType"/>; used for matching.</summary>
    public string NormalizedMatchValue { get; set; } = string.Empty;

    /// <summary>Lower values are evaluated first.</summary>
    public int Priority { get; set; }

    public bool IsEnabled { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }

    public Guid? CreatedBy { get; set; }
}
