using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using SreAgentTeamsBridge.Services;

namespace SreAgentTeamsBridge.Functions;

public sealed class AlertCleanupFunction(
    IAlertIncidentStore incidents,
    ILogger<AlertCleanupFunction> logger)
{
    [Function("CleanupAlertIncidents")]
    public async Task Run(
        [TimerTrigger("%ALERT_CLEANUP_SCHEDULE%")] TimerInfo timer,
        CancellationToken cancellationToken)
    {
        await incidents.DeleteExpiredAsync(cancellationToken);
        logger.LogInformation("Expired alert incident records were cleaned up at {Time}", DateTimeOffset.UtcNow);
    }
}