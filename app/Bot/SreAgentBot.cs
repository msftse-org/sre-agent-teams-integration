using Microsoft.Agents.Builder;
using Microsoft.Agents.Builder.Compat;
using Microsoft.Agents.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SreAgentTeamsBridge.Models;
using SreAgentTeamsBridge.Security;
using SreAgentTeamsBridge.Services;

namespace SreAgentTeamsBridge.Bot;

public sealed class SreAgentBot(
    IInvestigationQueue queue,
    TeamsAuthorization authorization,
    BridgeOptions options,
    IServiceProvider services,
    IReplyReceiptStore receipts,
    ILogger<SreAgentBot> logger) : ActivityHandler
{
    protected override async Task OnMessageActivityAsync(
        ITurnContext<IMessageActivity> turnContext, CancellationToken cancellationToken)
    {
        if (turnContext.Identity?.IsAuthenticated != true)
            throw new UnauthorizedAccessException("An authenticated Connector activity is required.");
        var caller = authorization.Authorize(turnContext.Activity)
            ?? throw new UnauthorizedAccessException("Teams caller is not authorized.");
        var activity = turnContext.Activity;
        var prompt = RemoveBotMention(activity).Trim();
        if (prompt.Length > 4000)
        {
            await turnContext.SendActivityAsync("Please limit your message to 4,000 characters.", cancellationToken: cancellationToken);
            return;
        }
        if (prompt.Equals("/stop", StringComparison.OrdinalIgnoreCase) ||
            prompt.Equals("stop", StringComparison.OrdinalIgnoreCase) ||
            prompt.Equals("stop investigation", StringComparison.OrdinalIgnoreCase))
        {
            await receipts.RequestCancelAsync(activity.Conversation?.Id ?? "", cancellationToken);
            await turnContext.SendActivityAsync(
                "Investigation stop requested. No new SRE investigation was started. An already-running investigation may finish its current step.",
                cancellationToken: cancellationToken);
            return;
        }
        var startsNewThread = !options.Echo &&
            (prompt.Equals("/start", StringComparison.OrdinalIgnoreCase) || prompt.StartsWith("/start ", StringComparison.OrdinalIgnoreCase));
        if (startsNewThread)
        {
            prompt = prompt["/start".Length..].Trim();
            await services.GetRequiredService<ThreadMapStore>().DeleteAsync(activity.GetConversationReference(), cancellationToken);
            if (string.IsNullOrWhiteSpace(prompt))
            {
                await turnContext.SendActivityAsync("Started a new SRE Agent conversation.", cancellationToken: cancellationToken);
                return;
            }
        }
        if (string.IsNullOrWhiteSpace(prompt))
        {
            await turnContext.SendActivityAsync(options.Echo ? "Send a message to test immediate and queued replies." :
                "Tag me with an Azure reliability question.", cancellationToken: cancellationToken);
            return;
        }
        var correlation = JobIdentity.Create(caller.TenantId, caller.UserId, options.AppId,
            activity.Conversation!.Id, activity.Id);
        var job = new InvestigationJob(prompt, caller.UserId, activity.From!.Name ?? "Teams user",
            activity.GetConversationReference(), startsNewThread, caller.TenantId, options.AppId,
            activity.Id, correlation, options.Echo ? "echo" : "sre");
        await queue.EnqueueAsync(job, cancellationToken);
        logger.LogInformation("Queued {Operation} {CorrelationId}", job.Operation, correlation);
        await turnContext.SendActivityAsync(options.Echo
            ? $"Echo: {prompt}\n\nReference: {correlation}"
            : $"Investigation queued. Reference: {correlation}", cancellationToken: cancellationToken);
    }

    private static string RemoveBotMention(IMessageActivity activity)
    {
        var text = activity.Text ?? string.Empty;
        foreach (var entity in activity.Entities ?? [])
        {
            if (entity.Type != "mention") continue;
            var mention = entity.GetAs<Mention>();
            if (mention is not null && mention.Mentioned?.Id == activity.Recipient?.Id && !string.IsNullOrWhiteSpace(mention.Text))
                text = text.Replace(mention.Text, string.Empty, StringComparison.OrdinalIgnoreCase);
        }
        return text;
    }
}
