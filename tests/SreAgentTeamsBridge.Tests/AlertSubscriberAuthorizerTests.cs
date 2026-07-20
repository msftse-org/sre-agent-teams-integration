using System.Net;
using System.Net.Http.Json;
using System.Text;
using Azure.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SreAgentTeamsBridge.Services;
using Xunit;

namespace SreAgentTeamsBridge.Tests;

public sealed class AlertSubscriberAuthorizerTests
{
    [Fact]
    public async Task IsAuthorizedAsync_DirectUser_DoesNotCallGraph()
    {
        var handler = new MembershipHandler([]);
        var authorizer = CreateAuthorizer(handler, "user-1", null);

        var authorized = await authorizer.IsAuthorizedAsync("user-1", TestContext.Current.CancellationToken);

        Assert.True(authorized);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task IsAuthorizedAsync_GroupMember_IsAuthorized()
    {
        var handler = new MembershipHandler(["group-2"]);
        var authorizer = CreateAuthorizer(handler, null, "group-1,group-2");

        var authorized = await authorizer.IsAuthorizedAsync("user-1", TestContext.Current.CancellationToken);

        Assert.True(authorized);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal("Bearer test-token", handler.Authorization);
    }

    [Fact]
    public async Task IsAuthorizedAsync_GraphFailure_FailsClosed()
    {
        var handler = new MembershipHandler([], HttpStatusCode.Forbidden);
        var authorizer = CreateAuthorizer(handler, null, "group-1");

        var authorized = await authorizer.IsAuthorizedAsync("user-1", TestContext.Current.CancellationToken);

        Assert.False(authorized);
    }

    [Fact]
    public async Task IsAuthorizedAsync_MoreThanTwentyGroups_BatchesRequests()
    {
        var groupIds = Enumerable.Range(1, 21).Select(index => $"group-{index}").ToArray();
        var handler = new MembershipHandler(["group-21"]);
        var authorizer = CreateAuthorizer(handler, null, string.Join(',', groupIds));

        var authorized = await authorizer.IsAuthorizedAsync("user-1", TestContext.Current.CancellationToken);

        Assert.True(authorized);
        Assert.Equal(2, handler.RequestCount);
    }

    private static AlertSubscriberAuthorizer CreateAuthorizer(
        MembershipHandler handler,
        string? userIds,
        string? groupIds)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ALERT_SUBSCRIBER_AAD_OBJECT_IDS"] = userIds,
                ["ALERT_SUBSCRIBER_AAD_GROUP_IDS"] = groupIds
            })
            .Build();
        return new AlertSubscriberAuthorizer(
            new HttpClient(handler),
            new TestCredential(),
            configuration,
            NullLogger<AlertSubscriberAuthorizer>.Instance);
    }

    private sealed class TestCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("test-token", DateTimeOffset.UtcNow.AddMinutes(5));

        public override ValueTask<AccessToken> GetTokenAsync(
            TokenRequestContext requestContext,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class MembershipHandler(
        string[] memberships,
        HttpStatusCode statusCode = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public string? Authorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            Authorization = request.Headers.Authorization?.ToString();
            var requestedGroupIds = request.Content is null
                ? []
                : (await request.Content.ReadFromJsonAsync<GroupRequest>(cancellationToken))?.GroupIds ?? [];
            var matchingMemberships = memberships
                .Intersect(requestedGroupIds, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(
                    System.Text.Json.JsonSerializer.Serialize(new { value = matchingMemberships }),
                    Encoding.UTF8,
                    "application/json")
            };
        }

        private sealed record GroupRequest(string[] GroupIds);
    }
}