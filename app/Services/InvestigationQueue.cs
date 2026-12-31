using Azure.Storage.Queues;
using Azure.Storage.Queues.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Agents.Core.Serialization;
using SreAgentTeamsBridge.Models;

namespace SreAgentTeamsBridge.Services;

public interface IInvestigationQueue
{
    Task EnqueueAsync(InvestigationJob job, CancellationToken cancellationToken);
}

public sealed class InvestigationQueue : IInvestigationQueue
{
    public const string QueueName = "sre-investigations";

    private readonly QueueClient _queue;

    public InvestigationQueue(IConfiguration configuration)
    {
        var options = new QueueClientOptions { MessageEncoding = QueueMessageEncoding.Base64 };
        var endpoint = configuration["AzureWebJobsStorage:queueServiceUri"];
        _queue = string.IsNullOrWhiteSpace(endpoint)
            ? new QueueClient(configuration["AzureWebJobsStorage"]
                ?? throw new InvalidOperationException("Storage is not configured."), QueueName, options)
            : new QueueClient(new Uri($"{endpoint.TrimEnd('/')}/{QueueName}"), StorageClients.Credential(configuration), options);
    }

    public async Task EnqueueAsync(InvestigationJob job, CancellationToken cancellationToken)
    {
        await _queue.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        await _queue.SendMessageAsync(ProtocolJsonSerializer.ToJson(job), cancellationToken);
    }
}