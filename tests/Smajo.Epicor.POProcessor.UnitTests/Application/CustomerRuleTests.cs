using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Application.Rules;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

/// <summary>Phase 1G-2 rule conditions, guard rails and outcomes (synthetic data only).</summary>
public sealed class CustomerRuleTests
{
    [Theory]
    [InlineData("header.grandTotal", RuleOperator.LessOrEqual, "1000.00", true)]
    [InlineData("header.grandTotal", RuleOperator.LessThan, "1000", false)]
    [InlineData("header.grandTotal", RuleOperator.GreaterThan, "999.99", true)]
    [InlineData("header.currency", RuleOperator.Equals, "eur", true)]
    [InlineData("header.orderDate", RuleOperator.GreaterOrEqual, "2026-01-01", true)]
    [InlineData("header.orderDate", RuleOperator.LessThan, "2026-01-15", false)]
    [InlineData("buyer.name", RuleOperator.Contains, "example", true)]
    [InlineData("buyer.name", RuleOperator.StartsWith, "Works", false)]
    [InlineData("header.remarks", RuleOperator.NotExists, null, true)]
    [InlineData("header.remarks", RuleOperator.Equals, "anything", false)]
    [InlineData("document.lineCount", RuleOperator.Equals, "2", true)]
    [InlineData("document.minOcrConfidence", RuleOperator.Exists, null, false)]
    [InlineData("document.extractionStatus", RuleOperator.Equals, "Completed", true)]
    public void Conditions_CompareByValueKind(string field, RuleOperator op, string? value, bool expected)
    {
        var (matched, results) = RuleConditionEvaluator.Evaluate([new RuleCondition(field, op, value)], Facts());

        Assert.Equal(expected, matched);
        Assert.Equal(expected, Assert.Single(results).Matched);
    }

    [Fact]
    public void Conditions_InList_AndAllConditionsMustHold()
    {
        var conditions = new[]
        {
            new RuleCondition("header.currency", RuleOperator.In, Values: ["USD", "EUR"]),
            new RuleCondition("header.grandTotal", RuleOperator.LessThan, "500"),
        };

        var (matched, results) = RuleConditionEvaluator.Evaluate(conditions, Facts());

        Assert.False(matched);
        Assert.Equal([true, false], results.Select(result => result.Matched));
    }

    [Theory]
    [InlineData("lineItems[0].quantity", RuleOperator.Equals, "1")]
    [InlineData("header.unknown", RuleOperator.Equals, "1")]
    [InlineData("header.grandTotal", RuleOperator.Contains, "1")]
    [InlineData("buyer.name", RuleOperator.LessThan, "x")]
    [InlineData("header.grandTotal", RuleOperator.Equals, "1,000")]
    [InlineData("header.orderDate", RuleOperator.Equals, "31.01.2026")]
    [InlineData("header.purchaseOrderNumber", RuleOperator.Equals, null)]
    public void Validate_RejectsInvalidConditions(string field, RuleOperator op, string? value) =>
        Assert.Throws<InvalidRequestException>(() => RuleConditionEvaluator.Validate([new RuleCondition(field, op, value)]));

    [Fact]
    public void Validate_RequiresAtLeastOneCondition() =>
        Assert.Throws<InvalidRequestException>(() => RuleConditionEvaluator.Validate([]));

    [Fact]
    public void Guards_AutoApprove_StopOnUncertainData()
    {
        var uncertain = Facts(states: [new FieldStateDto("header.orderDate", FieldExtractionState.Ambiguous, null)], poNumber: null);
        var failures = RuleGuards.Check(RuleAction.AutoApprove, new RuleGuardContext(uncertain, CustomerMatched: false, DocumentReviewStatus.NeedsCorrection, IsCorrected: true, Guid.NewGuid()));

        Assert.Equal(
            [RuleGuards.CustomerNotMatched, RuleGuards.DocumentCorrected, RuleGuards.NotPendingReview, RuleGuards.CustomerPoNumberMissing, RuleGuards.UncertainFields, RuleGuards.DuplicatePurchaseOrder],
            failures);
        Assert.Empty(RuleGuards.Check(RuleAction.AutoApprove, Clean()));
    }

    [Fact]
    public void Guards_AutoReject_OnlyNeedMatchedCustomerAndOpenReview()
    {
        var uncertain = Facts(states: [new FieldStateDto("header.orderDate", FieldExtractionState.Ambiguous, null)], poNumber: null);

        Assert.Empty(RuleGuards.Check(RuleAction.AutoReject, new RuleGuardContext(uncertain, true, DocumentReviewStatus.NeedsCorrection, false, null)));
        Assert.Equal([RuleGuards.ReviewClosed], RuleGuards.Check(RuleAction.AutoReject, new RuleGuardContext(uncertain, true, DocumentReviewStatus.Approved, false, null)));
    }

    [Fact]
    public void EvaluateOne_ShadowNeverApplies_AndOnlyTheFirstActiveRuleActs()
    {
        var condition = new[] { new RuleCondition("header.purchaseOrderNumber", RuleOperator.Exists) };
        var active = new EffectiveRule(Guid.NewGuid(), Guid.NewGuid(), 1, "Active", RuleAction.AutoApprove, RuleMode.Active, 1, condition, null);
        var shadow = active with { Mode = RuleMode.Shadow };

        Assert.Equal(RuleEvaluationOutcome.Applied, RuleEngine.EvaluateOne(active, Clean(), alreadyActed: false).Outcome);
        Assert.Equal(RuleEvaluationOutcome.Superseded, RuleEngine.EvaluateOne(active, Clean(), alreadyActed: true).Outcome);
        Assert.Equal(RuleEvaluationOutcome.ShadowMatched, RuleEngine.EvaluateOne(shadow, Clean(), alreadyActed: false).Outcome);
        Assert.Equal(RuleEvaluationOutcome.BlockedByGuard, RuleEngine.EvaluateOne(active, Clean() with { IsCorrected = true }, alreadyActed: false).Outcome);
        Assert.Equal(
            RuleEvaluationOutcome.NotMatched,
            RuleEngine.EvaluateOne(active with { Conditions = [new RuleCondition("header.remarks", RuleOperator.Exists)] }, Clean(), alreadyActed: false).Outcome);
    }

    private static RuleGuardContext Clean() => new(Facts(), CustomerMatched: true, DocumentReviewStatus.PendingReview, IsCorrected: false, DuplicateOfDocumentId: null);

    private static RuleFacts Facts(IReadOnlyList<FieldStateDto>? states = null, string? poNumber = "SYN-PO-1")
    {
        var order = new PurchaseOrder(
            new PurchaseOrderHeader
            {
                PurchaseOrderNumber = poNumber,
                OrderDate = new DateOnly(2026, 1, 15),
                Currency = CurrencyCode.Create("EUR"),
                GrandTotal = new Money(1000.00m, CurrencyCode.Create("EUR")),
                Buyer = new Party { Name = "Example Works Ltd" },
            },
            [new PurchaseOrderLineItem(), new PurchaseOrderLineItem()]);
        var extraction = new PurchaseOrderExtractionResultDto(
            Guid.NewGuid(), null, PurchaseOrderExtractionStatus.Completed, null, [], [], [], states ?? [], [], null, null, null, null);
        return new RuleFacts(order, extraction, MinOcrConfidence: null);
    }
}
