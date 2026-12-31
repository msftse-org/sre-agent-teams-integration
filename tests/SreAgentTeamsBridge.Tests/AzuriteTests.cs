using Azure.Data.Tables;
using Azure.Storage.Queues;
using Microsoft.Agents.Core.Serialization;
using Microsoft.Extensions.Configuration;
using SreAgentTeamsBridge.Models;
using SreAgentTeamsBridge.Services;
using Xunit;

namespace SreAgentTeamsBridge.Tests;

public sealed class AzuriteFactAttribute : FactAttribute
{
    public AzuriteFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("RUN_AZURITE_TESTS") != "1")
            Skip = "Set RUN_AZURITE_TESTS=1 with a local Azurite emulator running.";
    }
}

public sealed class AzuriteTests
{
    private static IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["AzureWebJobsStorage"] = "UseDevelopmentStorage=true" }).Build();

    [AzuriteFact]
    public async Task Queue_client_preserves_tenant_user_and_conversation_reference()
    {
        var config = Config();
        var activity = MessagingTests.Message();
        var id = Guid.NewGuid().ToString("N");
        var job = new InvestigationJob("local emulator test", MessagingTests.UserA, "test",
            activity.GetConversationReference(), TenantId: MessagingTests.TenantA, BotAppId: MessagingTests.AppId,
            ActivityId: id, CorrelationId: id, Operation: "echo");
        var rawQueue = new QueueClient("UseDevelopmentStorage=true", InvestigationQueue.QueueName,
            new QueueClientOptions { MessageEncoding = QueueMessageEncoding.Base64 });
        await rawQueue.CreateIfNotExistsAsync();
        await rawQueue.ClearMessagesAsync();
        try
        {
            await new InvestigationQueue(config).EnqueueAsync(job, CancellationToken.None);
            var received = await rawQueue.ReceiveMessageAsync();
            Assert.NotNull(received.Value);
            var restored = ProtocolJsonSerializer.ToObject<InvestigationJob>(received.Value.Body.ToString());
            Assert.Equal(id, restored.CorrelationId);
            Assert.Equal(MessagingTests.TenantA, restored.ConversationReference.Conversation.TenantId);
            Assert.Equal(MessagingTests.UserA, restored.ConversationReference.User.AadObjectId);
            Assert.Equal(MessagingTests.ServiceUrl, restored.ConversationReference.ServiceUrl);
            await rawQueue.DeleteMessageAsync(received.Value.MessageId, received.Value.PopReceipt);
        }
        finally { await rawQueue.ClearMessagesAsync(); }
    }

    [AzuriteFact]
    public async Task Receipt_lease_blocks_concurrent_delivery_and_remembers_completion()
    {
        var store = new ReplyReceiptStore(Config());
        var id = Guid.NewGuid().ToString("N");
        var lease = await store.AcquireAsync(id, CancellationToken.None);
        Assert.False(lease.Completed);
        Assert.False(lease.Busy);
        var duplicate = await store.AcquireAsync(id, CancellationToken.None);
        Assert.True(duplicate.Busy);
        await store.CompleteAsync(lease, CancellationToken.None);
        Assert.True((await store.AcquireAsync(id, CancellationToken.None)).Completed);
    }

    [AzuriteFact]
    public async Task Thread_map_does_not_share_results_between_tenants_or_users()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureWebJobsStorage"] = "UseDevelopmentStorage=true",
            ["THREAD_MAP_TABLE"] = "map" + Guid.NewGuid().ToString("N")
        }).Build();
        var store = new ThreadMapStore(config);
        var reference = MessagingTests.Message().GetConversationReference();
        try
        {
            await store.SetThreadIdAsync(reference, "original-thread", CancellationToken.None);
            Assert.Equal("original-thread", await store.GetThreadIdAsync(reference, CancellationToken.None));
            reference.Conversation.TenantId = MessagingTests.TenantB;
            Assert.Null(await store.GetThreadIdAsync(reference, CancellationToken.None));
            reference.Conversation.TenantId = MessagingTests.TenantA;
            reference.User.AadObjectId = MessagingTests.Uami;
            Assert.Null(await store.GetThreadIdAsync(reference, CancellationToken.None));
            reference.User.AadObjectId = MessagingTests.UserA;
            await store.DeleteAsync(reference, CancellationToken.None);
            Assert.Null(await store.GetThreadIdAsync(reference, CancellationToken.None));
        }
        finally
        {
            await new TableClient("UseDevelopmentStorage=true", config["THREAD_MAP_TABLE"]).DeleteAsync();
        }
    }
}
