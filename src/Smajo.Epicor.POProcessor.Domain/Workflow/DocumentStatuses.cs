namespace Smajo.Epicor.POProcessor.Domain.Workflow;

// Status dimensions of a stored purchase-order document. They are independent of each other and of the extraction
// status of an extraction result (PurchaseOrderExtractionStatus): processing is owned by the Worker, review by users and
// rules, integration by the (future) Epicor Sales Order integration. Integration never changes the review status, so an
// integration failure can never undo an approval. Names are persisted as text, so members must never be renamed.

/// <summary>Technical processing state of an uploaded document (upload → OCR/extraction).</summary>
public enum DocumentProcessingStatus
{
    /// <summary>The PDF is stored; no processing job exists yet.</summary>
    Uploaded = 1,

    /// <summary>A processing job is waiting for the Worker.</summary>
    Queued = 2,

    /// <summary>The Worker is extracting the document.</summary>
    Processing = 3,

    /// <summary>Extraction finished and its results are stored (the extraction itself may still require review).</summary>
    Processed = 4,

    /// <summary>Processing failed technically (for example an invalid PDF); no extraction result is available.</summary>
    ProcessingFailed = 5,
}

/// <summary>Business review state of a processed document.</summary>
public enum DocumentReviewStatus
{
    /// <summary>Ready for an approver's decision.</summary>
    PendingReview = 1,

    /// <summary>Extracted data is incomplete or questioned and must be corrected before approval.</summary>
    NeedsCorrection = 2,

    /// <summary>Approved (terminal for review).</summary>
    Approved = 3,

    /// <summary>Rejected (terminal for review).</summary>
    Rejected = 4,
}

/// <summary>State of the Epicor Sales Order integration of an approved document.</summary>
public enum DocumentIntegrationStatus
{
    /// <summary>No integration requested (not approved yet, or integration disabled).</summary>
    NotRequested = 1,

    /// <summary>An integration job exists and waits for the integration worker.</summary>
    IntegrationPending = 2,

    /// <summary>An integration attempt is running.</summary>
    IntegrationInProgress = 3,

    /// <summary>The last attempt failed; the approval is unaffected.</summary>
    IntegrationFailed = 4,

    /// <summary>The Sales Order exists in Epicor.</summary>
    Integrated = 5,
}

/// <summary>Which status dimension a recorded transition belongs to.</summary>
public enum WorkflowStatusKind
{
    Processing = 1,
    Review = 2,
    Integration = 3,
}

/// <summary>The business or technical action that caused a status transition.</summary>
public enum WorkflowAction
{
    /// <summary>Processing finished; sets the initial review status.</summary>
    ProcessingCompleted = 1,

    /// <summary>Processing failed technically.</summary>
    ProcessingFailed = 2,

    /// <summary>A reviewer sent the document back for correction (comment required).</summary>
    RequestCorrection = 3,

    /// <summary>One or more fields were corrected (comment required); returns the document to review.</summary>
    Correct = 4,

    /// <summary>Manual approval (comment optional).</summary>
    Approve = 5,

    /// <summary>Manual rejection (comment required).</summary>
    Reject = 6,

    /// <summary>Approval by a customer rule.</summary>
    AutoApprove = 7,

    /// <summary>Rejection by a customer rule.</summary>
    AutoReject = 8,

    /// <summary>Phase 1H: the approval queued the Sales Order integration (outbox job written).</summary>
    IntegrationRequested = 9,

    /// <summary>Phase 1H: the target accepted the Sales Order.</summary>
    IntegrationSucceeded = 10,

    /// <summary>Phase 1H: the integration failed permanently or exhausted its retries.</summary>
    IntegrationFailed = 11,

    /// <summary>Phase 1H: an Administrator queued a failed integration again.</summary>
    IntegrationRetried = 12,
}

/// <summary>Who performed an action.</summary>
public enum ActorType
{
    /// <summary>An authenticated user.</summary>
    User = 1,

    /// <summary>The application itself (for example the processing Worker).</summary>
    System = 2,

    /// <summary>A configured customer rule.</summary>
    Rule = 3,
}
