using Microsoft.Bot.Builder;
using Microsoft.Bot.Schema;
using Microsoft.Extensions.Logging;
using SreAgentTeamsBridge.Models;
using SreAgentTeamsBridge.Services;

namespace SreAgentTeamsBridge.Bot;

public sealed class SreAgentBot(
    InvestigationQueue queue,
    ThreadMapStore threadMap,
    ILogger<SreAgentBot> logger) : ActivityHandler
{
    protected override async Task OnMessageActivityAsync(
        ITurnContext<IMessageActivity> turnContext,
        CancellationToken cancellationToken)
    {
        var prompt = RemoveBotMention(turnContext.Activity).Trim();
        var startsNewThread = prompt.Equals("/start", StringComparison.OrdinalIgnoreCase) ||
            prompt.StartsWith("/start ", StringComparison.OrdinalIgnoreCase);
        if (startsNewThread)
        {
            prompt = prompt["/start".Length..].Trim();
            await threadMap.DeleteAsync(turnContext.Activity.GetConversationReference(), cancellationToken);
            if (string.IsNullOrWhiteSpace(prompt))
            {
                await turnContext.SendActivityAsync(
                    "Started a new SRE Agent conversation.",
                    cancellationToken: cancellationToken);
                return;
            }
        }

        if (string.IsNullOrWhiteSpace(prompt))
        {
            await turnContext.SendActivityAsync(
                "Tag me with an investigation request, for example: `@sre-agent why is AKS CPU high?`",
                cancellationToken: cancellationToken);
            return;
        }

        var activity = turnContext.Activity;
        var job = new InvestigationJob(
            prompt,
            activity.From?.AadObjectId ?? activity.From?.Id ?? "teams-user",
            activity.From?.Name ?? "Teams user",
            activity.GetConversationReference(),
            startsNewThread);

        await queue.EnqueueAsync(job, cancellationToken);
        logger.LogInformation(
            "Queued SRE investigation for Teams conversation {ConversationId}",
            activity.Conversation?.Id);

    }

    protected override async Task OnMembersAddedAsync(
        IList<ChannelAccount> membersAdded,
        ITurnContext<IConversationUpdateActivity> turnContext,
        CancellationToken cancellationToken)
    {
        foreach (var member in membersAdded.Where(member => member.Id != turnContext.Activity.Recipient?.Id))
        {
            await turnContext.SendActivityAsync(
                "Tag me with an Azure reliability question and I'll ask the SRE Agent to investigate it.",
                cancellationToken: cancellationToken);
        }
    }

    private static string RemoveBotMention(IMessageActivity activity)
    {
        var text = activity.Text ?? string.Empty;
        var mentions = activity.Entities?
            .Where(entity => string.Equals(entity.Type, "mention", StringComparison.OrdinalIgnoreCase))
            .Select(entity => entity.GetAs<Mention>())
            .Where(mention => mention?.Mentioned?.Id == activity.Recipient?.Id)
            .ToList() ?? [];

        return mentions.Aggregate(text, (current, mention) =>
            string.IsNullOrWhiteSpace(mention.Text)
                ? current
                : current.Replace(mention.Text, string.Empty, StringComparison.OrdinalIgnoreCase));
    }
}