using Microsoft.Agents.Authentication;
using SreAgentTeamsBridge.Bot;
using SreAgentTeamsBridge.Models;
using SreAgentTeamsBridge.Security;

namespace SreAgentTeamsBridge.Services;

public interface IProactiveMessenger
{
    Task SendAsync(InvestigationJob job, string text, CancellationToken cancellationToken);
}

public sealed class ProactiveMessenger(AdapterWithErrorHandler adapter, TeamsAuthorization authorization,
    BridgeOptions options) : IProactiveMessenger
{
    public async Task SendAsync(InvestigationJob job, string text, CancellationToken cancellationToken)
    {
        if (!authorization.Authorize(job))
            throw new UnauthorizedAccessException("Queued Teams destination is not authorized.");
        // Server-created identity selects outbound credentials only. It is never used for HTTP authentication.
        await adapter.ContinueConversationAsync(AgentClaims.CreateIdentity(options.AppId),
            job.ConversationReference,
            async (context, token) => await context.SendActivityAsync(text, cancellationToken: token),
            cancellationToken);
    }
}
