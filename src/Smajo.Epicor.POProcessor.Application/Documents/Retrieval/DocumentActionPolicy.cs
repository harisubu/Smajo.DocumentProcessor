using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Application.Documents.Retrieval;

/// <summary>Review workflow settings. Bound from the <c>Workflow</c> configuration section.</summary>
public sealed class WorkflowOptions
{
    public const string SectionName = "Workflow";

    /// <summary>
    /// Four-eyes approval (decision D3, default on): a user who made any correction on a document cannot approve it.
    /// Rejecting stays allowed. Only an Administrator may change this setting.
    /// </summary>
    public bool RequireFourEyesApproval { get; set; } = true;
}

/// <summary>The facts about a document and user that decide which review actions are offered.</summary>
public sealed record DocumentActionContext(
    DocumentProcessingStatus ProcessingStatus,
    DocumentReviewStatus? ReviewStatus,
    bool IsArchived,
    bool HasCustomerPoNumber,
    bool IsCustomerPoNumberAmbiguous,
    bool UserHasCorrected,
    IReadOnlyCollection<string> UserPermissions);

/// <summary>
/// Decides the review actions of a document for the current user (transition table of Phase 1A-R). The UI shows the
/// result; Phase 1F commands enforce the same policy. An action is omitted when the user lacks the permission or the
/// review status does not allow it; it is listed in <c>blockers</c> when a business rule prevents it.
/// </summary>
public static class DocumentActionPolicy
{
    public const string CustomerPoNumberMissing = "CustomerPoNumberMissing";
    public const string CustomerPoNumberAmbiguous = "CustomerPoNumberAmbiguous";
    public const string FourEyes = "FourEyesApproval";

    public static (IReadOnlyList<string> Allowed, IReadOnlyList<ActionBlocker> Blockers) Evaluate(DocumentActionContext context, WorkflowOptions options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);

        var allowed = new List<string>();
        var blockers = new List<ActionBlocker>();
        if (context.IsArchived || context.ProcessingStatus != DocumentProcessingStatus.Processed || context.ReviewStatus is not { } review)
        {
            return (allowed, blockers);
        }

        var open = review is DocumentReviewStatus.PendingReview or DocumentReviewStatus.NeedsCorrection;
        bool Has(string permission) => context.UserPermissions.Contains(permission);

        if (open && Has(Permissions.DocumentsCorrect))
        {
            allowed.Add(DocumentActions.Correct);
        }

        if (review == DocumentReviewStatus.PendingReview && Has(Permissions.DocumentsApprove))
        {
            allowed.Add(DocumentActions.RequestCorrection);

            // Decision D4: approval is blocked only when the customer PO number is missing or ambiguous.
            var approvalBlockers = new List<ActionBlocker>();
            if (!context.HasCustomerPoNumber)
            {
                approvalBlockers.Add(context.IsCustomerPoNumberAmbiguous
                    ? new ActionBlocker(DocumentActions.Approve, CustomerPoNumberAmbiguous, "Several customer PO numbers were found; select or correct the PO number first.")
                    : new ActionBlocker(DocumentActions.Approve, CustomerPoNumberMissing, "The customer PO number is missing; correct it first."));
            }

            if (options.RequireFourEyesApproval && context.UserHasCorrected)
            {
                approvalBlockers.Add(new ActionBlocker(DocumentActions.Approve, FourEyes, "You corrected this document; another user must approve it."));
            }

            if (approvalBlockers.Count == 0)
            {
                allowed.Add(DocumentActions.Approve);
            }

            blockers.AddRange(approvalBlockers);
        }

        if (open && Has(Permissions.DocumentsReject))
        {
            allowed.Add(DocumentActions.Reject);
        }

        return (allowed, blockers);
    }
}
