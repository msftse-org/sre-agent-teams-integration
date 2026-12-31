using Microsoft.Azure.Functions.Worker;
using Microsoft.Agents.Core.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SreAgentTeamsBridge.Models;
using SreAgentTeamsBridge.Security;
using SreAgentTeamsBridge.Services;

namespace SreAgentTeamsBridge.Functions;

public sealed class InvestigationWorker(
    IServiceProvider services,
    IProactiveMessenger messenger,
    TeamsAuthorization authorization,
    ILogger<InvestigationWorker> logger)
{
    [Function("ProcessInvestigation")]
    public async Task Run(
        [QueueTrigger(InvestigationQueue.QueueName, Connection = "AzureWebJobsStorage")] string payload,
        CancellationToken cancellationToken)
    {
        var job = ProtocolJsonSerializer.ToObject<InvestigationJob>(payload)
            ?? throw new InvalidOperationException("The queued payload is invalid.");
        // Recheck authorization at execution time, before backend access or delivery.
        if (!authorization.Authorize(job))
        {
            logger.LogWarning("Rejected queued job with invalid or revoked authorization");
            // A stale or revoked job must not be retried indefinitely. It is
            // already rejected before backend access or proactive delivery.
            return;
        }
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = job.CorrelationId });
        if (job.Operation == "echo")
        {
            var receipts = services.GetRequiredService<IReplyReceiptStore>();
            var lease = await receipts.AcquireAsync(job.CorrelationId, cancellationToken);
            if (lease.Completed) return;
            if (lease.Busy) throw new InvalidOperationException("Echo delivery is already in progress; retry later.");
            await messenger.SendAsync(job, $"Queued echo: {job.Prompt}\n\nReference: {job.CorrelationId}", cancellationToken);
            await receipts.CompleteAsync(lease, cancellationToken);
            logger.LogInformation("Delivered queued echo");
            return;
        }
        // Lazy resolution keeps messaging-only mode independent of any SRE configuration.
        var sreAgent = services.GetRequiredService<SreAgentClient>();
        var threadMap = services.GetRequiredService<ThreadMapStore>();
        var receiptStore = services.GetRequiredService<IReplyReceiptStore>();
        if (await receiptStore.IsCancelledAsync(job.ConversationReference.Conversation?.Id ?? "", cancellationToken))
        {
            logger.LogInformation("Cancelled queued SRE investigation");
            return;
        }
        string reply;
        try
        {
            var threadId = job.StartNewThread ? null :
                await threadMap.GetThreadIdAsync(job.ConversationReference, cancellationToken);
            var result = await sreAgent.RespondAsync(job.Prompt, job.UserId, job.DisplayName, threadId,
                async progress =>
                {
                    if (await receiptStore.IsCancelledAsync(job.ConversationReference.Conversation?.Id ?? "", cancellationToken))
                        throw new OperationCanceledException("Investigation cancelled by Teams user.", cancellationToken);
                    await SendProgressAsync(job, progress, cancellationToken);
                }, cancellationToken);
            await threadMap.SetThreadIdAsync(job.ConversationReference, result.ThreadId, cancellationToken);
            reply = FormatResult(result);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("SRE investigation failed ({ErrorType})", exception.GetType().Name);
            reply = "The SRE investigation failed before completing. Check the bridge's Application Insights logs and try again.";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("SRE investigation cancelled by user");
            return;
        }
        await messenger.SendAsync(job, reply, cancellationToken);
    }

    private static string FormatResult(InvestigationResult result)
    {
        var warnings = result.Warnings is { Count: > 0 }
            ? $"\n\n**Issues encountered**\n{string.Join("\n", result.Warnings.Select(warning => $"- {warning}"))}"
            : string.Empty;
        var response = $"{result.Response}{warnings}";
        return response.Length <= 24000 ? response : string.Concat(response.AsSpan(0, 24000), "\n\n_Response truncated._");
    }

    private async Task SendProgressAsync(InvestigationJob job, InvestigationProgress progress, CancellationToken cancellationToken)
    {
        try
        {
            await messenger.SendAsync(job, $"{(progress.IsWarning ? "Warning: " : "")}{progress.Text}", cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Unable to relay progress ({ErrorType})", exception.GetType().Name);
        }
    }
}
