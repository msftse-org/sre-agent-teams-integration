using Microsoft.Bot.Builder;
using Microsoft.Bot.Connector;
using Microsoft.Bot.Schema;
using Microsoft.Extensions.Logging;

namespace SreAgentTeamsBridge.Services;

public interface ITeamsUserIdentityResolver
{
    Task<string?> ResolveAadObjectIdAsync(
        ITurnContext<IMessageActivity> turnContext,
        CancellationToken cancellationToken);
}

public sealed class TeamsUserIdentityResolver(
    ILogger<TeamsUserIdentityResolver> logger) : ITeamsUserIdentityResolver
{
    public async Task<string?> ResolveAadObjectIdAsync(
        ITurnContext<IMessageActivity> turnContext,
        CancellationToken cancellationToken)
    {
        var activity = turnContext.Activity;
        if (!string.IsNullOrWhiteSpace(activity.From?.AadObjectId))
        {
            return activity.From.AadObjectId;
        }

        if (string.IsNullOrWhiteSpace(activity.From?.Id) ||
            string.IsNullOrWhiteSpace(activity.Conversation?.Id))
        {
            return null;
        }

        try
        {
            var connector = turnContext.TurnState.Get<IConnectorClient>();
            if (connector is null)
            {
                logger.LogWarning("Teams sender identity lookup has no connector client");
                return null;
            }

            if (connector.Conversations is not Conversations conversations)
            {
                logger.LogWarning("Teams sender identity lookup has an unsupported connector client");
                return null;
            }

            var member = await conversations.GetConversationMemberAsync(
                userId: activity.From.Id,
                conversationId: activity.Conversation.Id,
                cancellationToken: cancellationToken);
            if (string.IsNullOrWhiteSpace(member.AadObjectId))
            {
                logger.LogWarning("Teams sender lookup returned no Entra object ID");
                return null;
            }

            return member.AadObjectId;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not resolve the Teams sender Entra object ID");
            return null;
        }
    }
}