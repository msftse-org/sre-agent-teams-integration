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
        var response = result.Response.Length <= 24000
            ? result.Response
            : string.Concat(result.Response.AsSpan(0, 24000), "\n\n_Response truncated._");

        return response;
    }
}