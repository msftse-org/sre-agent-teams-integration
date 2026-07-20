using SreAgentTeamsBridge.Models;
using Xunit;

namespace SreAgentTeamsBridge.Tests;

public sealed class AzureMonitorAlertParserTests
{
    [Fact]
    public void Parse_CommonSchemaFiredAlert_ReturnsNormalizedAlert()
    {
        var alert = AzureMonitorAlertParser.Parse(FiredPayload);

        Assert.Equal("/subscriptions/sub/providers/Microsoft.AlertsManagement/alerts/alert-1", alert.AlertId);
        Assert.Equal("Sev2", alert.Severity);
        Assert.Equal("/subscriptions/sub/resourceGroups/rg-app/providers/Microsoft.ContainerService/managedClusters/aks-prod", alert.TargetResourceId);
        Assert.True(alert.IsFired);
        Assert.False(alert.IsResolved);
        Assert.Equal(DateTimeOffset.Parse("2026-07-20T10:15:00Z"), alert.FiredAt);
    }

    [Fact]
    public void Parse_MissingAlertId_ThrowsFormatException()
    {
        var payload = FiredPayload.Replace(
            "\"alertId\": \"/subscriptions/sub/providers/Microsoft.AlertsManagement/alerts/alert-1\",",
            string.Empty,
            StringComparison.Ordinal);

        var exception = Assert.Throws<FormatException>(() => AzureMonitorAlertParser.Parse(payload));

        Assert.Contains("alertId", exception.Message);
    }

    [Fact]
    public void EventKey_IsStableForRetriesAndDifferentForResolution()
    {
        var first = AzureMonitorAlertParser.Parse(FiredPayload);
        var retry = AzureMonitorAlertParser.Parse(FiredPayload);
        var resolved = AzureMonitorAlertParser.Parse(
            FiredPayload
                .Replace("\"monitorCondition\": \"Fired\"", "\"monitorCondition\": \"Resolved\"")
                .Replace(
                    "\"firedDateTime\": \"2026-07-20T10:15:00Z\"",
                    "\"firedDateTime\": \"2026-07-20T10:15:00Z\", \"resolvedDateTime\": \"2026-07-20T10:45:00Z\""));

        Assert.Equal(first.EventKey, retry.EventKey);
        Assert.NotEqual(first.EventKey, resolved.EventKey);
    }

    private const string FiredPayload = """
        {
          "schemaId": "azureMonitorCommonAlertSchema",
          "data": {
            "essentials": {
              "alertId": "/subscriptions/sub/providers/Microsoft.AlertsManagement/alerts/alert-1",
              "alertRule": "AKS node CPU high",
              "severity": "Sev2",
              "signalType": "Metric",
              "monitorCondition": "Fired",
              "monitoringService": "Platform",
              "alertTargetIDs": [
                "/subscriptions/sub/resourceGroups/rg-app/providers/Microsoft.ContainerService/managedClusters/aks-prod"
              ],
              "firedDateTime": "2026-07-20T10:15:00Z",
              "description": "Node CPU exceeded 90 percent.",
              "alertRuleUrl": "https://portal.azure.com/#view/Microsoft_Azure_Monitoring/AlertDetails"
            },
            "alertContext": {}
          }
        }
        """;
}