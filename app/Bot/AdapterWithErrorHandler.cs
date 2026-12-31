using Microsoft.Agents.Builder;
using Microsoft.Extensions.Logging;

namespace SreAgentTeamsBridge.Bot;

// Custom Functions transport over the supported Agents SDK adapter. Authentication
// runs in MessagesFunction. This adapter has no in-memory background activity queue.
public sealed class AdapterWithErrorHandler : ChannelServiceAdapterBase
{
    public AdapterWithErrorHandler(IChannelServiceClientFactory factory, ILogger<AdapterWithErrorHandler> logger)
        : base(factory, logger)
    {
        OnTurnError = (_, exception) =>
        {
            logger.LogError("Agent turn failed ({ErrorType})", exception.GetType().Name);
            // Propagate failure for HTTP/durable queue retry without logging response bodies.
            return Task.FromException(new InvalidOperationException("Agent turn failed."));
        };
    }
}
