namespace Smajo.Epicor.POProcessor.Domain.Customers;

// Our organisation is the seller: the buyer on an incoming purchase order is our customer. Which extracted field
// identifies a customer is configuration (customer identification mappings), never hard-coded.

/// <summary>Outcome of matching a document to a customer. Persisted as text; never rename members.</summary>
public enum CustomerMatchStatus
{
    /// <summary>Not attempted yet (document not processed).</summary>
    Pending = 1,

    /// <summary>Exactly one customer matched a configured mapping.</summary>
    Matched = 2,

    /// <summary>No mapping matched, or the source field was missing or ambiguous.</summary>
    Unidentified = 3,

    /// <summary>Several customers matched; a user must decide.</summary>
    Conflict = 4,

    /// <summary>A user assigned the customer.</summary>
    ManuallyAssigned = 5,
}

/// <summary>How a mapping's value is compared with the extracted value. Persisted as text; never rename members.</summary>
public enum CustomerMatchType
{
    /// <summary>Ordinal equality after trimming.</summary>
    Exact = 1,

    /// <summary>Case, whitespace and punctuation insensitive.</summary>
    NormalizedText = 2,

    /// <summary>Tax registration id; country prefix and separators ignored.</summary>
    TaxId = 3,

    /// <summary>The domain part of an e-mail address.</summary>
    EmailDomain = 4,
}
