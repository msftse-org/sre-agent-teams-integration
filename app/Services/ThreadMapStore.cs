using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Data.Tables;
using Microsoft.Bot.Schema;
using Microsoft.Extensions.Configuration;

namespace SreAgentTeamsBridge.Services;

public sealed class ThreadMapStore
{
    private const string PartitionKey = "teams-conversations";
    private static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(10);
    private readonly TableClient _table;
    private readonly TimeSpan _idleTimeout;

    public ThreadMapStore(IConfiguration configuration)
    {
        var connectionString = configuration["AzureWebJobsStorage"]
            ?? throw new InvalidOperationException("AzureWebJobsStorage is not configured.");
        var tableName = configuration["THREAD_MAP_TABLE"] ?? "threadmap";
        _table = new TableClient(connectionString, tableName);
        _idleTimeout = int.TryParse(configuration["THREAD_IDLE_TIMEOUT_MINUTES"], out var minutes) && minutes > 0
            ? TimeSpan.FromMinutes(minutes)
            : DefaultIdleTimeout;
    }

    public async Task<string?> GetThreadIdAsync(
        ConversationReference conversationReference,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await _table.GetEntityAsync<ThreadMapEntity>(
                PartitionKey,
                CreateRowKey(conversationReference),
                cancellationToken: cancellationToken);

            var lastActivity = response.Value.LastActivityUtc ?? response.Value.Timestamp;
            if (lastActivity is { } lastActivityUtc &&
                DateTimeOffset.UtcNow - lastActivityUtc > _idleTimeout)
            {
                // The conversation has been idle beyond the timeout, so start a fresh SRE thread.
                await DeleteAsync(conversationReference, cancellationToken);
                return null;
            }

            return response.Value.ThreadId;
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    }

    public async Task SetThreadIdAsync(
        ConversationReference conversationReference,
        string threadId,
        CancellationToken cancellationToken)
    {
        await _table.CreateIfNotExistsAsync(cancellationToken);
        await _table.UpsertEntityAsync(
            new ThreadMapEntity
            {
                PartitionKey = PartitionKey,
                RowKey = CreateRowKey(conversationReference),
                ThreadId = threadId,
                ConversationId = conversationReference.Conversation?.Id,
                ChannelId = conversationReference.ChannelId,
                LastActivityUtc = DateTimeOffset.UtcNow
            },
            TableUpdateMode.Replace,
            cancellationToken);
    }

    public async Task DeleteAsync(
        ConversationReference conversationReference,
        CancellationToken cancellationToken)
    {
        try
        {
            await _table.DeleteEntityAsync(
                PartitionKey,
                CreateRowKey(conversationReference),
                ETag.All,
                cancellationToken);
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
        }
    }

    private static string CreateRowKey(ConversationReference conversationReference)
    {
        var identity = $"{conversationReference.ChannelId}|{conversationReference.Conversation?.Id}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
    }

    private sealed class ThreadMapEntity : ITableEntity
    {
        public string PartitionKey { get; set; } = string.Empty;
        public string RowKey { get; set; } = string.Empty;
        public DateTimeOffset? Timestamp { get; set; }
        public ETag ETag { get; set; }
        public string ThreadId { get; set; } = string.Empty;
        public string? ConversationId { get; set; }
        public string? ChannelId { get; set; }
        public DateTimeOffset? LastActivityUtc { get; set; }
    }
}