using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using SreAgentTeamsBridge.Models;
using SreAgentTeamsBridge.Services;

namespace SreAgentTeamsBridge.Functions;

public sealed class AlertIngressFunction(
    AlertOrchestrator orchestrator,
    ILogger<AlertIngressFunction> logger)
{
    [Function("AlertIngress")]
    public async Task<IActionResult> Run(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "alerts")] HttpRequest request,
        CancellationToken cancellationToken)
    {
        string payload;
        using (var reader = new StreamReader(request.Body))
        {
            payload = await reader.ReadToEndAsync(cancellationToken);
        }

        AzureMonitorAlert alert;
        try
        {
            alert = AzureMonitorAlertParser.Parse(payload);
        }
        catch (FormatException exception)
        {
            logger.LogWarning(exception, "Rejected an invalid Azure Monitor alert payload");
            return new BadRequestObjectResult(new { error = exception.Message });
        }

        var result = await orchestrator.ProcessAsync(alert, cancellationToken);
        logger.LogInformation(
            "Processed Azure Monitor alert {AlertId} with result {Status}",
            alert.AlertId,
            result.Status);

        return result.Status switch
        {
            AlertProcessingStatus.NoDestination => new ConflictObjectResult(new { status = result.Status.ToString(), result.Message }),
            AlertProcessingStatus.Queued => new ObjectResult(new { status = result.Status.ToString(), result.Message }) { StatusCode = StatusCodes.Status202Accepted },
            _ => new OkObjectResult(new { status = result.Status.ToString(), result.Message })
        };
    }
}