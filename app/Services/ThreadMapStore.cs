using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Data.Tables;
using Microsoft.Agents.Core.Models;
using Microsoft.Extensions.Configuration;

namespace SreAgentTeamsBridge.Services;

public sealed class ThreadMapStore
{
    private const string PartitionKey = "teams-conversations-v2";
    private readonly TableClient _table;

    public ThreadMapStore(IConfiguration configuration)
    {
        _table = StorageClients.Table(configuration, configuration["THREAD_MAP_TABLE"] ?? "threadmap");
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
                ChannelId = conversationReference.ChannelId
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
        var identity = System.Text.Json.JsonSerializer.Serialize(new[] {
            conversationReference.ChannelId?.ToString(), conversationReference.Conversation?.TenantId,
            conversationReference.Agent?.Id, conversationReference.User?.AadObjectId,
            conversationReference.Conversation?.Id });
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
    }
}