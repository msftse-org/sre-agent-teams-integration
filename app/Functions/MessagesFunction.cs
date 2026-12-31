using System.Security.Claims;
using System.Text.Json;
using Microsoft.Agents.Builder;
using Microsoft.Agents.Core.Models;
using Microsoft.Agents.Core.Serialization;
using Microsoft.Agents.Core.Validation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using SreAgentTeamsBridge.Bot;
using SreAgentTeamsBridge.Security;

namespace SreAgentTeamsBridge.Functions;

public sealed class MessagesFunction(AdapterWithErrorHandler adapter, IAgent agent, TeamsAuthorization authorization)
{
    [Function("Messages")]
    public async Task<IActionResult> Run(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "messages")] HttpRequest request)
    {
        // Functions does not run the normal ASP.NET authorization pipeline. Invoke
        // the actual bearer handler, regardless of the existing HttpContext.User.
        var authentication = await request.HttpContext.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);
        if (!authentication.Succeeded || authentication.Principal?.Identity is not ClaimsIdentity { IsAuthenticated: true } identity)
            return new UnauthorizedResult();
        request.HttpContext.User = authentication.Principal;

        IActivity? activity;
        try
        {
            using var data = await JsonDocument.ParseAsync(request.Body, cancellationToken: request.HttpContext.RequestAborted);
            activity = ProtocolJsonSerializer.ToObject<IActivity>(data.RootElement.GetRawText());
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            return new BadRequestResult();
        }
        if (activity is null || !activity.Validate(ValidationContext.Channel | ValidationContext.Receiver))
            return new BadRequestResult();
        var serviceUrl = identity.FindFirst("serviceurl")?.Value ?? identity.FindFirst("serviceUrl")?.Value;
        if (string.IsNullOrWhiteSpace(serviceUrl) ||
            !string.Equals(serviceUrl.TrimEnd('/'), activity.ServiceUrl?.TrimEnd('/'), StringComparison.Ordinal))
            return new UnauthorizedResult();
        if (authorization.Authorize(activity) is null)
            return new StatusCodeResult(StatusCodes.Status403Forbidden);
        if (activity.Type != ActivityTypes.Message)
            return new OkResult();
        // Replies go through the Connector. Ignore caller-selected stream/expectReplies modes.
        activity.DeliveryMode = DeliveryModes.Normal;
        await adapter.ProcessActivityAsync(identity, activity, agent.OnTurnAsync, request.HttpContext.RequestAborted);
        return new OkResult();
    }
}
