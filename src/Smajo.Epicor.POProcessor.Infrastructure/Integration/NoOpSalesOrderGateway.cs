using Smajo.Epicor.POProcessor.Application.Integration;

namespace Smajo.Epicor.POProcessor.Infrastructure.Integration;

/// <summary>
/// Phase 1H target without connectivity (<c>Integration:Target = NoOp</c>): proves the outbox, worker, retry and
/// monitoring pipeline end to end. It sends nothing. A valid order (customer PO number and at least one line) is
/// accepted with the reference <c>noop:{idempotency key}</c>, which can never be mistaken for an Epicor Sales Order
/// number; an order without lines is rejected permanently, as a real target would.
/// </summary>
internal sealed class NoOpSalesOrderGateway : ISalesOrderGateway
{
    public string TargetKind => IntegrationOptions.NoOpTarget;

    public Task<ExternalDocumentReference?> FindExistingAsync(string idempotencyKey, CancellationToken cancellationToken) =>
        Task.FromResult<ExternalDocumentReference?>(null);

    public Task<SalesOrderResult> SubmitAsync(SalesOrderRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.CustomerPoNumber) || request.PurchaseOrder.LineItems.Count == 0)
        {
            return Task.FromResult(SalesOrderResult.PermanentFailure("OrderIncomplete", "A Sales Order needs the customer PO number and at least one line."));
        }

        return Task.FromResult(SalesOrderResult.Success(new ExternalDocumentReference(TargetKind, $"noop:{request.IdempotencyKey}", null)));
    }
}
