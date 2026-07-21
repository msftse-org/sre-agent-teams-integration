using Microsoft.Bot.Builder;
using Microsoft.Bot.Schema;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SreAgentTeamsBridge.Models;
using SreAgentTeamsBridge.Services;
using System.Text.RegularExpressions;

namespace SreAgentTeamsBridge.Bot;

public sealed class SreAgentBot(
    InvestigationQueue queue,
    ThreadMapStore threadMap,
    IAlertDestinationStore alertDestinations,
    IAlertSubscriberAuthorizer alertSubscriberAuthorizer,
    ITeamsUserIdentityResolver teamsUserIdentityResolver,
    ILogger<SreAgentBot> logger) : ActivityHandler
{
    private static readonly Regex LeadingTeamsMention = new(
        @"^\s*<at>[^<]*</at>\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    protected override async Task OnMessageActivityAsync(
        ITurnContext<IMessageActivity> turnContext,
        CancellationToken cancellationToken)
    {
        var prompt = RemoveBotMention(turnContext.Activity).Trim();
        if (prompt.Equals("/subscribe-alerts", StringComparison.OrdinalIgnoreCase) ||
            prompt.Equals("/unsubscribe-alerts", StringComparison.OrdinalIgnoreCase))
        {
            await ConfigureAlertSubscriptionAsync(turnContext, prompt, cancellationToken);
            return;
        }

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

    private async Task ConfigureAlertSubscriptionAsync(
        ITurnContext<IMessageActivity> turnContext,
        string command,
        CancellationToken cancellationToken)
    {
        var userId = await teamsUserIdentityResolver.ResolveAadObjectIdAsync(
            turnContext,
            cancellationToken);
        if (!await alertSubscriberAuthorizer.IsAuthorizedAsync(userId, cancellationToken))
        {
            await turnContext.SendActivityAsync(
                "You are not authorized to change the automated alert destination.",
                cancellationToken: cancellationToken);
            return;
        }

        if (command.Equals("/unsubscribe-alerts", StringComparison.OrdinalIgnoreCase))
        {
            await alertDestinations.DeleteAsync(cancellationToken);
            await turnContext.SendActivityAsync(
                "Automated Azure alert notifications are disabled.",
                cancellationToken: cancellationToken);
            return;
        }

        await alertDestinations.SetAsync(turnContext.Activity.GetConversationReference(), cancellationToken);
        await turnContext.SendActivityAsync(
            "This conversation will receive Azure alert notifications, investigation progress, and RCA results.",
            cancellationToken: cancellationToken);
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

    internal static string RemoveBotMention(IMessageActivity activity)
    {
        var text = activity.Text ?? string.Empty;
        var mentions = activity.Entities?
            .Where(entity => string.Equals(entity.Type, "mention", StringComparison.OrdinalIgnoreCase))
            .Select(entity => entity.GetAs<Mention>())
            .Where(mention => mention is not null)
            .ToList() ?? [];

        foreach (var mention in mentions)
        {
            if (string.IsNullOrWhiteSpace(mention.Text))
            {
                continue;
            }

            var isRecipient = mention.Mentioned?.Id == activity.Recipient?.Id;
            var isLeading = text.TrimStart().StartsWith(mention.Text, StringComparison.OrdinalIgnoreCase);
            if (isRecipient || isLeading)
            {
                text = text.Replace(mention.Text, string.Empty, StringComparison.OrdinalIgnoreCase);
            }
        }

        return LeadingTeamsMention.Replace(text, string.Empty);
    }
}