using Microsoft.Bot.Schema;
using SreAgentTeamsBridge.Models;
using SreAgentTeamsBridge.Services;
using Xunit;

namespace SreAgentTeamsBridge.Tests;

public sealed class AlertOrchestratorTests
{
    [Fact]
    public async Task ProcessAsync_FiredAlert_NotifiesAndQueuesInvestigation()
    {
        var fixture = new Fixture();

        var result = await fixture.Orchestrator.ProcessAsync(CreateAlert("Fired"), TestContext.Current.CancellationToken);

        Assert.Equal(AlertProcessingStatus.Queued, result.Status);
        var job = Assert.Single(fixture.Queue.Jobs);
        Assert.Equal("AzureMonitor", job.Source);
        Assert.Contains("likely root cause", job.Prompt);
        Assert.Contains("Investigation queued", Assert.Single(fixture.Notifier.Messages));
    }

    [Fact]
    public async Task ProcessAsync_DuplicateFiredAlert_DoesNotNotifyOrQueueAgain()
    {
        var fixture = new Fixture();
        var alert = CreateAlert("Fired");
        await fixture.Orchestrator.ProcessAsync(alert, TestContext.Current.CancellationToken);

        var result = await fixture.Orchestrator.ProcessAsync(alert, TestContext.Current.CancellationToken);

        Assert.Equal(AlertProcessingStatus.Duplicate, result.Status);
        Assert.Single(fixture.Queue.Jobs);
        Assert.Single(fixture.Notifier.Messages);
    }

    [Fact]
    public async Task ProcessAsync_ResolvedAlert_PostsStatusWithoutInvestigation()
    {
        var fixture = new Fixture();

        var result = await fixture.Orchestrator.ProcessAsync(CreateAlert("Resolved"), TestContext.Current.CancellationToken);

        Assert.Equal(AlertProcessingStatus.Resolved, result.Status);
        Assert.Empty(fixture.Queue.Jobs);
        Assert.Contains("alert resolved", Assert.Single(fixture.Notifier.Messages), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessAsync_UnconfiguredSeverity_IsIgnoredBeforeStorage()
    {
        var fixture = new Fixture();
        var alert = CreateAlert("Fired") with { Severity = "Sev3" };

        var result = await fixture.Orchestrator.ProcessAsync(alert, TestContext.Current.CancellationToken);

        Assert.Equal(AlertProcessingStatus.IgnoredSeverity, result.Status);
        Assert.Empty(fixture.Incidents.EventKeys);
        Assert.Empty(fixture.Queue.Jobs);
        Assert.Empty(fixture.Notifier.Messages);
    }

    [Fact]
    public async Task ProcessAsync_QueueFailure_ReleasesEventForActionGroupRetry()
    {
        var fixture = new Fixture();
        var alert = CreateAlert("Fired");
        fixture.Queue.Failure = new InvalidOperationException("Queue unavailable");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Orchestrator.ProcessAsync(alert, TestContext.Current.CancellationToken));

        Assert.Empty(fixture.Incidents.EventKeys);
        fixture.Queue.Failure = null;

        var retry = await fixture.Orchestrator.ProcessAsync(alert, TestContext.Current.CancellationToken);

        Assert.Equal(AlertProcessingStatus.Queued, retry.Status);
        Assert.Single(fixture.Queue.Jobs);
    }

    private static AzureMonitorAlert CreateAlert(string condition) => new(
        "/subscriptions/sub/providers/Microsoft.AlertsManagement/alerts/alert-1",
        "AKS node CPU high",
        "Sev2",
        condition,
        "/subscriptions/sub/resourceGroups/rg-app/providers/Microsoft.ContainerService/managedClusters/aks-prod",
        "Metric",
        "Platform",
        DateTimeOffset.Parse("2026-07-20T10:15:00Z"),
        condition == "Resolved" ? DateTimeOffset.Parse("2026-07-20T10:45:00Z") : null,
        "Node CPU exceeded 90 percent.",
        null);

    private sealed class Fixture
    {
        public FakeIncidentStore Incidents { get; } = new();
        public FakeQueue Queue { get; } = new();
        public FakeNotifier Notifier { get; } = new();
        public AlertOrchestrator Orchestrator { get; }

        public Fixture()
        {
            Orchestrator = new AlertOrchestrator(
                new AlertOptions(["Sev0", "Sev1", "Sev2"]),
                Incidents,
                new FakeDestinationStore(),
                Queue,
                Notifier);
        }
    }

    private sealed class FakeIncidentStore : IAlertIncidentStore
    {
        public HashSet<string> EventKeys { get; } = [];

        public Task<bool> TryAcceptEventAsync(AzureMonitorAlert alert, CancellationToken cancellationToken) =>
            Task.FromResult(EventKeys.Add(alert.EventKey));

        public Task ReleaseEventAsync(AzureMonitorAlert alert, CancellationToken cancellationToken)
        {
            EventKeys.Remove(alert.EventKey);
            return Task.CompletedTask;
        }

        public Task<string?> GetThreadIdAsync(string alertId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public Task SetInvestigationResultAsync(
            string alertId,
            string threadId,
            string status,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteExpiredAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeDestinationStore : IAlertDestinationStore
    {
        private ConversationReference? _reference = new()
        {
            ChannelId = "msteams",
            Conversation = new ConversationAccount(id: "conversation-1")
        };

        public Task<ConversationReference?> GetAsync(CancellationToken cancellationToken) => Task.FromResult(_reference);

        public Task SetAsync(ConversationReference conversationReference, CancellationToken cancellationToken)
        {
            _reference = conversationReference;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(CancellationToken cancellationToken)
        {
            _reference = null;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeQueue : IInvestigationQueue
    {
        public List<InvestigationJob> Jobs { get; } = [];
        public Exception? Failure { get; set; }

        public Task EnqueueAsync(InvestigationJob job, CancellationToken cancellationToken)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Jobs.Add(job);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeNotifier : ITeamsAlertNotifier
    {
        public List<string> Messages { get; } = [];

        public Task SendAsync(
            ConversationReference conversationReference,
            string message,
            CancellationToken cancellationToken)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }
}