using Microsoft.Bot.Builder;
using Microsoft.Bot.Builder.Integration.AspNet.Core;
using Microsoft.Bot.Schema;
using Microsoft.Extensions.Configuration;

namespace SreAgentTeamsBridge.Services;

public sealed class TeamsAlertNotifier(CloudAdapter adapter, IConfiguration configuration) : ITeamsAlertNotifier
{
    public async Task SendAsync(
        ConversationReference conversationReference,
        string message,
        CancellationToken cancellationToken)
    {
        var appId = configuration["MicrosoftAppId"]
            ?? throw new InvalidOperationException("MicrosoftAppId is not configured.");
        await adapter.ContinueConversationAsync(
            appId,
            conversationReference,
            async (turnContext, token) => await turnContext.SendActivityAsync(message, cancellationToken: token),
            cancellationToken);
    }
}