using Azure.Storage.Queues;
using Azure.Storage.Queues.Models;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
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
        var connectionString = configuration["AzureWebJobsStorage"]
            ?? throw new InvalidOperationException("AzureWebJobsStorage is not configured.");
        _queue = new QueueClient(
            connectionString,
            QueueName,
            new QueueClientOptions { MessageEncoding = QueueMessageEncoding.Base64 });
    }

    public async Task EnqueueAsync(InvestigationJob job, CancellationToken cancellationToken)
    {
        await _queue.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        await _queue.SendMessageAsync(JsonConvert.SerializeObject(job), cancellationToken);
    }
}