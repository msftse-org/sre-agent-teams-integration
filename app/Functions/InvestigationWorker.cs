using Microsoft.Azure.Functions.Worker;
using Microsoft.Bot.Builder;
using Microsoft.Bot.Builder.Integration.AspNet.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using SreAgentTeamsBridge.Models;
using SreAgentTeamsBridge.Services;

namespace SreAgentTeamsBridge.Functions;

public sealed class InvestigationWorker(
    SreAgentClient sreAgent,
    ThreadMapStore threadMap,
    CloudAdapter adapter,
    IConfiguration configuration,
    ILogger<InvestigationWorker> logger)
{
    [Function("ProcessInvestigation")]
    public async Task Run(
        [QueueTrigger(InvestigationQueue.QueueName, Connection = "AzureWebJobsStorage")] string payload,
        CancellationToken cancellationToken)
    {
        var job = JsonConvert.DeserializeObject<InvestigationJob>(payload)
            ?? throw new InvalidOperationException("The queued investigation payload is invalid.");

        string reply;
        try
        {
            var threadId = job.StartNewThread
                ? null
                : await threadMap.GetThreadIdAsync(job.ConversationReference, cancellationToken);
            var result = await sreAgent.RespondAsync(
                job.Prompt,
                job.UserId,
                job.DisplayName,
                threadId,
                progress => SendProgressAsync(job, progress, cancellationToken),
                cancellationToken);
            await threadMap.SetThreadIdAsync(job.ConversationReference, result.ThreadId, cancellationToken);
            reply = FormatResult(result);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "SRE investigation failed for {ConversationId}", job.ConversationReference.Conversation?.Id);
            reply = "The SRE investigation failed before completing. Check the bridge's Application Insights logs and try again.";
        }

        var appId = configuration["MicrosoftAppId"]
            ?? throw new InvalidOperationException("MicrosoftAppId is not configured.");

        await adapter.ContinueConversationAsync(
            appId,
            job.ConversationReference,
            async (turnContext, token) => await turnContext.SendActivityAsync(reply, cancellationToken: token),
            cancellationToken);
    }

    private static string FormatResult(InvestigationResult result)
    {
        var warnings = result.Warnings is { Count: > 0 }
            ? $"\n\n**Issues encountered**\n{string.Join("\n", result.Warnings.Select(warning => $"- {warning}"))}"
            : string.Empty;
        var fullResponse = $"{result.Response}{warnings}";
        var response = fullResponse.Length <= 24000
            ? fullResponse
            : string.Concat(fullResponse.AsSpan(0, 24000), "\n\n_Response truncated._");

        return response;
    }

    private async Task SendProgressAsync(
        InvestigationJob job,
        InvestigationProgress progress,
        CancellationToken cancellationToken)
    {
        try
        {
            var appId = configuration["MicrosoftAppId"]
                ?? throw new InvalidOperationException("MicrosoftAppId is not configured.");
            var prefix = progress.IsWarning ? "Warning: " : "";
            await adapter.ContinueConversationAsync(
                appId,
                job.ConversationReference,
                async (turnContext, token) => await turnContext.SendActivityAsync(
                    $"{prefix}{progress.Text}",
                    cancellationToken: token),
                cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Unable to relay SRE progress for conversation {ConversationId}",
                job.ConversationReference.Conversation?.Id);
        }
    }
}