using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace SreAgentTeamsBridge.Models;

public sealed record AzureMonitorAlert(
    string AlertId,
    string AlertRule,
    string Severity,
    string MonitorCondition,
    string TargetResourceId,
    string SignalType,
    string MonitoringService,
    DateTimeOffset? FiredAt,
    DateTimeOffset? ResolvedAt,
    string? Description,
    string? PortalLink)
{
    public bool IsFired => MonitorCondition.Equals("Fired", StringComparison.OrdinalIgnoreCase);
    public bool IsResolved => MonitorCondition.Equals("Resolved", StringComparison.OrdinalIgnoreCase);

    public string EventKey
    {
        get
        {
            var identity = $"{AlertId}|{MonitorCondition}|{FiredAt:O}|{ResolvedAt:O}";
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
        }
    }
}

public static class AzureMonitorAlertParser
{
    public static AzureMonitorAlert Parse(string payload)
    {
        JObject document;
        try
        {
            document = JObject.Parse(payload);
        }
        catch (Exception exception) when (exception is Newtonsoft.Json.JsonException or ArgumentException)
        {
            throw new FormatException("The request body is not valid JSON.", exception);
        }

        var essentials = document["data"]?["essentials"] as JObject
            ?? throw new FormatException("The common alert schema data.essentials object is required.");
        var alertId = RequiredString(essentials, "alertId");
        var monitorCondition = RequiredString(essentials, "monitorCondition");
        if (!monitorCondition.Equals("Fired", StringComparison.OrdinalIgnoreCase) &&
            !monitorCondition.Equals("Resolved", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException("monitorCondition must be Fired or Resolved.");
        }

        return new AzureMonitorAlert(
            alertId,
            RequiredString(essentials, "alertRule"),
            RequiredString(essentials, "severity"),
            monitorCondition,
            FirstString(essentials["alertTargetIDs"]) ?? string.Empty,
            OptionalString(essentials, "signalType") ?? "Unknown",
            OptionalString(essentials, "monitoringService") ?? "Unknown",
            OptionalTimestamp(essentials, "firedDateTime"),
            OptionalTimestamp(essentials, "resolvedDateTime"),
            OptionalString(essentials, "description"),
            OptionalString(essentials, "alertRuleUrl"));
    }

    private static string RequiredString(JObject source, string propertyName) =>
        OptionalString(source, propertyName)
        ?? throw new FormatException($"data.essentials.{propertyName} is required.");

    private static string? OptionalString(JObject source, string propertyName)
    {
        var value = source[propertyName]?.Value<string>()?.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string? FirstString(JToken? token) =>
        token is JArray values
            ? values.Values<string>().FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim()
            : null;

    private static DateTimeOffset? OptionalTimestamp(JObject source, string propertyName)
    {
        var value = OptionalString(source, propertyName);
        if (value is null)
        {
            return null;
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp)
            ? timestamp
            : throw new FormatException($"data.essentials.{propertyName} must be an ISO 8601 timestamp.");
    }
}