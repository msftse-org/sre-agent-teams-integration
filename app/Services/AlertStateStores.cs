using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Data.Tables;
using Microsoft.Bot.Schema;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using SreAgentTeamsBridge.Models;

namespace SreAgentTeamsBridge.Services;

public sealed class AlertIncidentStore : IAlertIncidentStore, IInvestigationConcurrencyGate
{
    private const string EventPartition = "events";
    private const string IncidentPartition = "incidents";
    private const string LeasePartition = "leases";
    private readonly TableClient _table;
    private readonly TimeSpan _retention;
    private readonly int _concurrency;

    public AlertIncidentStore(IConfiguration configuration)
    {
        var connectionString = configuration["AzureWebJobsStorage"]
            ?? throw new InvalidOperationException("AzureWebJobsStorage is not configured.");
        _table = new TableClient(connectionString, configuration["ALERT_INCIDENT_TABLE"] ?? "alertincidents");
        _retention = TimeSpan.FromDays(ParsePositiveInt(configuration["ALERT_RETENTION_DAYS"], 30));
        _concurrency = ParsePositiveInt(configuration["ALERT_MAX_CONCURRENT_INVESTIGATIONS"], 3);
    }

    public async Task<bool> TryAcceptEventAsync(AzureMonitorAlert alert, CancellationToken cancellationToken)
    {
        await _table.CreateIfNotExistsAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        try
        {
            await _table.AddEntityAsync(
                new AlertEventEntity
                {
                    PartitionKey = EventPartition,
                    RowKey = alert.EventKey,
                    AlertId = alert.AlertId,
                    MonitorCondition = alert.MonitorCondition,
                    ExpiresAt = now.Add(_retention)
                },
                cancellationToken);
        }
        catch (RequestFailedException exception) when (exception.Status == 409)
        {
            return false;
        }

        await _table.UpsertEntityAsync(
            new AlertIncidentEntity
            {
                PartitionKey = IncidentPartition,
                RowKey = CreateAlertKey(alert.AlertId),
                AlertId = alert.AlertId,
                AlertRule = alert.AlertRule,
                Severity = alert.Severity,
                ResourceId = alert.TargetResourceId,
                Status = alert.IsResolved ? "Resolved" : "Queued",
                ExpiresAt = now.Add(_retention)
            },
            TableUpdateMode.Merge,
            cancellationToken);
        return true;
    }

    public async Task ReleaseEventAsync(AzureMonitorAlert alert, CancellationToken cancellationToken)
    {
        try
        {
            await _table.DeleteEntityAsync(EventPartition, alert.EventKey, ETag.All, cancellationToken);
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
        }
    }

    public async Task<string?> GetThreadIdAsync(string alertId, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _table.GetEntityAsync<AlertIncidentEntity>(
                IncidentPartition,
                CreateAlertKey(alertId),
                cancellationToken: cancellationToken);
            return response.Value.ThreadId;
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    }

    public async Task SetInvestigationResultAsync(
        string alertId,
        string threadId,
        string status,
        CancellationToken cancellationToken)
    {
        await _table.UpsertEntityAsync(
            new AlertIncidentEntity
            {
                PartitionKey = IncidentPartition,
                RowKey = CreateAlertKey(alertId),
                AlertId = alertId,
                ThreadId = threadId,
                Status = status,
                ExpiresAt = DateTimeOffset.UtcNow.Add(_retention)
            },
            TableUpdateMode.Merge,
            cancellationToken);
    }

    public async Task DeleteExpiredAsync(CancellationToken cancellationToken)
    {
        await _table.CreateIfNotExistsAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        await foreach (var entity in _table.QueryAsync<ExpiringEntity>(
            entity => entity.ExpiresAt < now,
            cancellationToken: cancellationToken))
        {
            await _table.DeleteEntityAsync(entity.PartitionKey, entity.RowKey, ETag.All, cancellationToken);
        }
    }

    public async Task<IAsyncDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        await _table.CreateIfNotExistsAsync(cancellationToken);
        var owner = Guid.NewGuid().ToString("N");
        while (true)
        {
            for (var index = 0; index < _concurrency; index++)
            {
                var rowKey = index.ToString("D3");
                if (await TryAcquireSlotAsync(rowKey, owner, cancellationToken))
                {
                    return new InvestigationLease(_table, rowKey, owner);
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
        }
    }

    private async Task<bool> TryAcquireSlotAsync(string rowKey, string owner, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        try
        {
            var response = await _table.GetEntityAsync<ConcurrencyLeaseEntity>(
                LeasePartition,
                rowKey,
                cancellationToken: cancellationToken);
            var lease = response.Value;
            if (lease.LeaseExpiresAt > now)
            {
                return false;
            }

            lease.Owner = owner;
            lease.LeaseExpiresAt = now.AddMinutes(15);
            lease.ExpiresAt = now.Add(_retention);
            await _table.UpdateEntityAsync(lease, lease.ETag, TableUpdateMode.Replace, cancellationToken);
            return true;
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            try
            {
                await _table.AddEntityAsync(
                    new ConcurrencyLeaseEntity
                    {
                        PartitionKey = LeasePartition,
                        RowKey = rowKey,
                        Owner = owner,
                        LeaseExpiresAt = now.AddMinutes(15),
                        ExpiresAt = now.Add(_retention)
                    },
                    cancellationToken);
                return true;
            }
            catch (RequestFailedException addException) when (addException.Status == 409)
            {
                return false;
            }
        }
        catch (RequestFailedException exception) when (exception.Status == 412)
        {
            return false;
        }
    }

    private static int ParsePositiveInt(string? value, int defaultValue) =>
        int.TryParse(value, out var parsed) && parsed > 0 ? parsed : defaultValue;

    private static string CreateAlertKey(string alertId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(alertId))).ToLowerInvariant();

    private sealed class InvestigationLease(TableClient table, string rowKey, string owner) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                var response = await table.GetEntityAsync<ConcurrencyLeaseEntity>(LeasePartition, rowKey);
                var lease = response.Value;
                if (!string.Equals(lease.Owner, owner, StringComparison.Ordinal))
                {
                    return;
                }

                lease.LeaseExpiresAt = DateTimeOffset.UtcNow;
                await table.UpdateEntityAsync(lease, lease.ETag, TableUpdateMode.Replace);
            }
            catch (RequestFailedException exception) when (exception.Status is 404 or 412)
            {
            }
        }
    }

    private sealed class AlertEventEntity : ITableEntity
    {
        public string PartitionKey { get; set; } = string.Empty;
        public string RowKey { get; set; } = string.Empty;
        public DateTimeOffset? Timestamp { get; set; }
        public ETag ETag { get; set; }
        public string AlertId { get; set; } = string.Empty;
        public string MonitorCondition { get; set; } = string.Empty;
        public DateTimeOffset ExpiresAt { get; set; }
    }

    private sealed class ExpiringEntity : ITableEntity
    {
        public string PartitionKey { get; set; } = string.Empty;
        public string RowKey { get; set; } = string.Empty;
        public DateTimeOffset? Timestamp { get; set; }
        public ETag ETag { get; set; }
        public DateTimeOffset ExpiresAt { get; set; }
    }

    private sealed class AlertIncidentEntity : ITableEntity
    {
        public string PartitionKey { get; set; } = string.Empty;
        public string RowKey { get; set; } = string.Empty;
        public DateTimeOffset? Timestamp { get; set; }
        public ETag ETag { get; set; }
        public string AlertId { get; set; } = string.Empty;
        public string? AlertRule { get; set; }
        public string? Severity { get; set; }
        public string? ResourceId { get; set; }
        public string? ThreadId { get; set; }
        public string Status { get; set; } = string.Empty;
        public DateTimeOffset ExpiresAt { get; set; }
    }

    private sealed class ConcurrencyLeaseEntity : ITableEntity
    {
        public string PartitionKey { get; set; } = string.Empty;
        public string RowKey { get; set; } = string.Empty;
        public DateTimeOffset? Timestamp { get; set; }
        public ETag ETag { get; set; }
        public string Owner { get; set; } = string.Empty;
        public DateTimeOffset LeaseExpiresAt { get; set; }
        public DateTimeOffset ExpiresAt { get; set; }
    }
}

public sealed class AlertDestinationStore : IAlertDestinationStore
{
    private const string PartitionKey = "destinations";
    private const string RowKey = "default";
    private readonly TableClient _table;

    public AlertDestinationStore(IConfiguration configuration)
    {
        var connectionString = configuration["AzureWebJobsStorage"]
            ?? throw new InvalidOperationException("AzureWebJobsStorage is not configured.");
        _table = new TableClient(connectionString, configuration["ALERT_DESTINATION_TABLE"] ?? "alertdestinations");
    }

    public async Task<ConversationReference?> GetAsync(CancellationToken cancellationToken)
    {
        try
        {
            var response = await _table.GetEntityAsync<TableEntity>(PartitionKey, RowKey, cancellationToken: cancellationToken);
            var payload = response.Value.GetString("ConversationReference");
            return payload is null ? null : JsonConvert.DeserializeObject<ConversationReference>(payload);
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    }

    public async Task SetAsync(ConversationReference conversationReference, CancellationToken cancellationToken)
    {
        await _table.CreateIfNotExistsAsync(cancellationToken);
        await _table.UpsertEntityAsync(
            new TableEntity(PartitionKey, RowKey)
            {
                ["ConversationReference"] = JsonConvert.SerializeObject(conversationReference),
                ["UpdatedAt"] = DateTimeOffset.UtcNow
            },
            TableUpdateMode.Replace,
            cancellationToken);
    }

    public async Task DeleteAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _table.DeleteEntityAsync(PartitionKey, RowKey, ETag.All, cancellationToken);
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
        }
    }
}