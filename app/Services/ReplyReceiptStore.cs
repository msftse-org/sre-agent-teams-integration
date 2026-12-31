using Azure;
using Azure.Data.Tables;
using Microsoft.Extensions.Configuration;

namespace SreAgentTeamsBridge.Services;

public sealed record DeliveryLease(string CorrelationId, ETag ETag, bool Completed = false, bool Busy = false);

public interface IReplyReceiptStore
{
    Task<DeliveryLease> AcquireAsync(string correlationId, CancellationToken cancellationToken);
    Task CompleteAsync(DeliveryLease lease, CancellationToken cancellationToken);
    Task RequestCancelAsync(string conversationId, CancellationToken cancellationToken);
    Task<bool> IsCancelledAsync(string conversationId, CancellationToken cancellationToken);
}

// Durable echo-delivery deduplication. Connector send and Table update are not a
// transaction: a crash between them can still duplicate a reply (at-least-once).
public sealed class ReplyReceiptStore(IConfiguration configuration) : IReplyReceiptStore
{
    private readonly TableClient _table = StorageClients.Table(configuration, "deliveryreceipts");

    public async Task<DeliveryLease> AcquireAsync(string correlationId, CancellationToken cancellationToken)
    {
        await _table.CreateIfNotExistsAsync(cancellationToken);
        var entity = new TableEntity("echo-v1", correlationId)
        {
            ["Complete"] = false,
            ["Expires"] = DateTimeOffset.UtcNow.AddMinutes(2)
        };
        try
        {
            var response = await _table.AddEntityAsync(entity, cancellationToken);
            return new DeliveryLease(correlationId, response.Headers.ETag ?? throw new InvalidOperationException("Storage did not return a delivery lease ETag."));
        }
        catch (RequestFailedException exception) when (exception.Status == 409)
        {
            var current = (await _table.GetEntityAsync<TableEntity>("echo-v1", correlationId,
                cancellationToken: cancellationToken)).Value;
            if (current.GetBoolean("Complete") == true)
                return new DeliveryLease(correlationId, current.ETag, Completed: true);
            if (current.GetDateTimeOffset("Expires") > DateTimeOffset.UtcNow)
                return new DeliveryLease(correlationId, current.ETag, Busy: true);
            try
            {
                var response = await _table.UpdateEntityAsync(entity, current.ETag,
                    TableUpdateMode.Replace, cancellationToken);
                return new DeliveryLease(correlationId, response.Headers.ETag ?? throw new InvalidOperationException("Storage did not return a delivery lease ETag."));
            }
            catch (RequestFailedException conflict) when (conflict.Status == 412)
            {
                return new DeliveryLease(correlationId, current.ETag, Busy: true);
            }
        }
    }

    public async Task CompleteAsync(DeliveryLease lease, CancellationToken cancellationToken) =>
        await _table.UpdateEntityAsync(new TableEntity("echo-v1", lease.CorrelationId) { ["Complete"] = true },
            lease.ETag, TableUpdateMode.Merge, cancellationToken);

    public async Task RequestCancelAsync(string conversationId, CancellationToken cancellationToken)
    {
        await _table.CreateIfNotExistsAsync(cancellationToken);
        await _table.UpsertEntityAsync(new TableEntity("cancel-v1", conversationId)
        {
            ["Cancelled"] = true,
            ["Expires"] = DateTimeOffset.UtcNow.AddHours(1)
        }, TableUpdateMode.Replace, cancellationToken);
    }

    public async Task<bool> IsCancelledAsync(string conversationId, CancellationToken cancellationToken)
    {
        try
        {
            var entity = (await _table.GetEntityAsync<TableEntity>("cancel-v1", conversationId,
                cancellationToken: cancellationToken)).Value;
            return entity.GetBoolean("Cancelled") == true && entity.GetDateTimeOffset("Expires") > DateTimeOffset.UtcNow;
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return false;
        }
    }
}
