using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders;

/// <summary>
/// Orchestrates purchase-order extraction for one document: runs the field strategies, resolves candidates, assembles
/// the canonical purchase order, validates it and returns the finished <see cref="PurchaseOrderExtractionResult"/>.
/// </summary>
/// <remarks>Contract only in Phase 4; implementations arrive with the header and line-item extraction phases.</remarks>
public interface IPurchaseOrderExtractor
{
    Task<PurchaseOrderExtractionResult> ExtractAsync(PurchaseOrderExtractionContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Proposes candidate values for one or more fields from the unified extracted document, each with evidence and, when
/// the strategy can estimate it, an <see cref="ExtractionConfidence"/>.
/// </summary>
/// <remarks>
/// Strategies propose; they never select, validate or modify the document. Customer-specific behaviour (labels,
/// layouts, formats) will be supplied by extraction profiles in a later phase, not hard-coded in strategies.
/// </remarks>
public interface IFieldExtractionStrategy
{
    /// <summary>Stable identifier recorded on candidates and evidence.</summary>
    ExtractionStrategyId Id { get; }

    Task<IReadOnlyList<FieldCandidate>> ProposeCandidatesAsync(PurchaseOrderExtractionContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Decides, per field, which candidate (if any) is selected and why. Produces one <see cref="FieldResolution"/> per
/// field that has candidates (and may report <see cref="FieldResolutionOutcome.NoCandidate"/> for expected fields).
/// </summary>
public interface IFieldResolver
{
    IReadOnlyList<FieldResolution> Resolve(IReadOnlyList<FieldCandidate> candidates, PurchaseOrderExtractionContext context);
}

/// <summary>
/// Validates a resolved purchase order. Reports structural and business issues; never changes values or confidences.
/// </summary>
/// <remarks>Business rules (required fields, totals reconciliation, line consistency) are defined in later phases.</remarks>
public interface IPurchaseOrderValidator
{
    ValidationReport Validate(PurchaseOrder purchaseOrder, PurchaseOrderExtractionContext context);
}
