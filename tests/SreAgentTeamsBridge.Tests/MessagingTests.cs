using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Agents.Authentication;
using Microsoft.Agents.Builder;
using Microsoft.Agents.Connector;
using Microsoft.Agents.Core.Models;
using Microsoft.Agents.Core.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Moq;
using SreAgentTeamsBridge.Bot;
using SreAgentTeamsBridge.Functions;
using SreAgentTeamsBridge.Models;
using SreAgentTeamsBridge.Security;
using SreAgentTeamsBridge.Services;
using Xunit;

namespace SreAgentTeamsBridge.Tests;

public sealed class MessagingTests
{
    // Synthetic identities and signing key: no Azure token or live Teams activity is used.
    public const string TenantA = "11111111-1111-4111-8111-111111111111";
    public const string TenantB = "22222222-2222-4222-8222-222222222222";
    public const string UserA = "33333333-3333-4333-8333-333333333333";
    public const string AppId = "44444444-4444-4444-8444-444444444444";
    public const string Uami = "55555555-5555-4555-8555-555555555555";
    public const string ServiceUrl = "https://smba.trafficmanager.net/emea/";

    public static Dictionary<string, string?> Settings(bool cross = true) => new()
    {
        ["MicrosoftAppId"] = AppId, ["MicrosoftAppTenantId"] = TenantB,
        ["BRIDGE_DEPLOYMENT_MODE"] = cross ? "cross_tenant" : "same_tenant",
        ["BRIDGE_BACKEND"] = "echo", ["BOT_FEDERATED_MI_CLIENT_ID"] = Uami,
        ["TEAMS_ALLOWED_TENANT_IDS"] = cross ? TenantA : TenantB,
        ["TEAMS_ALLOWED_USERS"] = cross ? $"{TenantA}:{UserA}" : "",
        ["AzureWebJobsStorage"] = "UseDevelopmentStorage=true"
    };

    public static Activity Message() => new()
    {
        Type = ActivityTypes.Message, Id = "activity-1", Text = "hello",
        ChannelId = "msteams", ServiceUrl = ServiceUrl,
        From = new ChannelAccount { Id = "29:user", AadObjectId = UserA, Name = "Test user" },
        Recipient = new ChannelAccount { Id = $"28:{AppId}" },
        Conversation = new ConversationAccount { Id = "conversation-1", TenantId = TenantA, ConversationType = "personal" },
        ChannelData = new { tenant = new { id = TenantA } }
    };

    [Theory]
    [InlineData("absent")]
    [InlineData("malformed")]
    [InlineData("wrong-audience")]
    [InlineData("wrong-issuer")]
    [InlineData("expired")]
    [InlineData("wrong-signature")]
    [InlineData("unendorsed")]
    [InlineData("wrong-service-url")]
    public async Task Rejects_invalid_authentication_before_any_side_effect(string scenario)
    {
        using var fixture = new Fixture(endorse: scenario != "unendorsed");
        var token = scenario switch
        {
            "absent" => null,
            "malformed" => "not.a.token",
            "wrong-audience" => fixture.Token(audience: Uami),
            "wrong-issuer" => fixture.Token(issuer: $"https://login.microsoftonline.com/{TenantA}/v2.0"),
            "expired" => fixture.Token(expired: true),
            "wrong-signature" => fixture.Token(foreignKey: true),
            "wrong-service-url" => fixture.Token(serviceUrl: "https://smba.trafficmanager.net/amer/"),
            _ => fixture.Token()
        };
        var result = await fixture.Request(Message(), token);
        Assert.IsType<UnauthorizedResult>(result);
        Assert.Empty(fixture.Queue.Jobs);
        Assert.Empty(fixture.Replies);
        Assert.Equal(0, fixture.FactoryCalls);
    }

    [Fact]
    public async Task HttpContext_user_cannot_bypass_bearer_validation()
    {
        using var fixture = new Fixture();
        var result = await fixture.Request(Message(), null, spoofUser: true);
        Assert.IsType<UnauthorizedResult>(result);
        Assert.Empty(fixture.Queue.Jobs);
    }

    [Theory]
    [InlineData("other-tenant")]
    [InlineData("other-user")]
    [InlineData("missing-user")]
    [InlineData("missing-tenant")]
    [InlineData("tenant-mismatch")]
    [InlineData("channel")]
    [InlineData("group-chat")]
    [InlineData("wrong-bot")]
    [InlineData("unsafe-url")]
    public async Task Rejects_unapproved_activity_identity(string scenario)
    {
        using var fixture = new Fixture();
        var activity = Message();
        switch (scenario)
        {
            case "other-tenant": activity.Conversation.TenantId = TenantB; activity.ChannelData = null; break;
            case "other-user": activity.From.AadObjectId = Uami; break;
            case "missing-user": activity.From.AadObjectId = null; break;
            case "missing-tenant": activity.Conversation.TenantId = null; activity.ChannelData = null; break;
            case "tenant-mismatch": activity.ChannelData = new { tenant = new { id = TenantB } }; break;
            case "channel": activity.ChannelId = "directline"; break;
            case "group-chat": activity.Conversation.ConversationType = "groupChat"; break;
            case "wrong-bot": activity.Recipient.Id = $"28:{Uami}"; break;
            case "unsafe-url": activity.ServiceUrl = "https://localhost/"; break;
        }
        var result = await fixture.Request(activity, fixture.Token(serviceUrl: activity.ServiceUrl));
        Assert.IsType<StatusCodeResult>(result);
        Assert.Equal(403, ((StatusCodeResult)result).StatusCode);
        Assert.Empty(fixture.Queue.Jobs);
        Assert.Equal(0, fixture.FactoryCalls);
    }

    [Fact]
    public async Task Authenticated_echo_roundtrips_queue_and_proactive_reply_with_no_sre_configuration()
    {
        using var fixture = new Fixture();
        Assert.IsType<OkResult>(await fixture.Request(Message(), fixture.Token()));
        var job = Assert.Single(fixture.Queue.Jobs);
        Assert.Equal(TenantA, job.TenantId);
        Assert.Equal(UserA, job.UserId);
        Assert.Equal(AppId, job.BotAppId);
        Assert.Equal(ServiceUrl, job.ConversationReference.ServiceUrl);
        Assert.Contains("Echo: hello", Assert.Single(fixture.Replies).Text);
        var restored = ProtocolJsonSerializer.ToObject<InvestigationJob>(ProtocolJsonSerializer.ToJson(job));
        Assert.Equal(TenantA, restored.ConversationReference.Conversation.TenantId);
        Assert.Equal($"28:{AppId}", restored.ConversationReference.Agent.Id);
        await fixture.Worker.Run(ProtocolJsonSerializer.ToJson(restored), CancellationToken.None);
        Assert.Equal(2, fixture.Replies.Count);
        Assert.Contains("Queued echo: hello", fixture.Replies[1].Text);
        Assert.All(fixture.Replies, reply => Assert.Equal("conversation-1", reply.Conversation.Id));
        Assert.All(fixture.Replies, reply => Assert.Equal(TenantA, reply.Conversation.TenantId));
        Assert.Null(fixture.Services.GetService<SreAgentClient>());
        Assert.Null(fixture.Services.GetService<ThreadMapStore>());
        // A completed queue replay must not send another proactive reply.
        await fixture.Worker.Run(ProtocolJsonSerializer.ToJson(restored), CancellationToken.None);
        Assert.Equal(2, fixture.Replies.Count);
    }

    [Fact]
    public async Task Queue_failure_is_not_acknowledged_as_success()
    {
        using var fixture = new Fixture();
        fixture.Queue.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Request(Message(), fixture.Token()));
        Assert.Empty(fixture.Replies);
    }

    [Fact]
    public async Task Malformed_body_is_rejected_after_authentication()
    {
        using var fixture = new Fixture();
        Assert.IsType<BadRequestResult>(await fixture.Request(Message(), fixture.Token(), body: "{"));
        Assert.Empty(fixture.Queue.Jobs);
    }

    [Fact]
    public async Task Worker_rechecks_revoked_user_and_destination_context()
    {
        using var fixture = new Fixture();
        await fixture.Request(Message(), fixture.Token());
        var job = Assert.Single(fixture.Queue.Jobs);
        var config = Settings();
        config["TEAMS_ALLOWED_USERS"] = "";
        var revoked = new TeamsAuthorization(new BridgeOptions(new ConfigurationBuilder().AddInMemoryCollection(config).Build()));
        var worker = new InvestigationWorker(fixture.Services, fixture.Services.GetRequiredService<IProactiveMessenger>(), revoked,
            NullLogger<InvestigationWorker>.Instance);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => worker.Run(ProtocolJsonSerializer.ToJson(job), CancellationToken.None));
        Assert.Single(fixture.Replies);
        job.ConversationReference.Conversation.TenantId = TenantB;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Worker.Run(ProtocolJsonSerializer.ToJson(job), CancellationToken.None));
        Assert.Single(fixture.Replies);
    }

    [Fact]
    public async Task Proactive_failure_is_retried_without_marking_delivery_complete()
    {
        using var fixture = new Fixture();
        await fixture.Request(Message(), fixture.Token());
        var job = Assert.Single(fixture.Queue.Jobs);
        var sender = new Mock<IProactiveMessenger>();
        sender.Setup(x => x.SendAsync(It.IsAny<InvestigationJob>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("simulated Connector failure"));
        var worker = new InvestigationWorker(fixture.Services, sender.Object,
            fixture.Services.GetRequiredService<TeamsAuthorization>(), NullLogger<InvestigationWorker>.Instance);
        await Assert.ThrowsAsync<IOException>(() => worker.Run(ProtocolJsonSerializer.ToJson(job), CancellationToken.None));
        Assert.Empty(fixture.Receipts.Completed);
    }

    [Fact]
    public async Task Same_tenant_mode_keeps_user_assigned_identity_authentication()
    {
        using var fixture = new Fixture(cross: false);
        var activity = Message();
        activity.Conversation.TenantId = TenantB;
        activity.ChannelData = null;
        Assert.IsType<OkResult>(await fixture.Request(activity, fixture.Token()));
        Assert.Single(fixture.Queue.Jobs);
        // Resolve the real MSAL connection without requesting any token.
        Assert.NotNull(fixture.Services.GetRequiredService<IConnections>().GetConnection("ServiceConnection"));
    }

    [Fact]
    public void Cross_tenant_federated_connection_resolves_without_a_secret()
    {
        using var fixture = new Fixture();
        var connection = fixture.Services.GetRequiredService<IConnections>().GetConnection("ServiceConnection");
        Assert.Equal(AppId, connection.ConnectionSettings.ClientId);
        Assert.Equal($"https://login.microsoftonline.com/{TenantB}", connection.ConnectionSettings.Authority);
        Assert.Contains("https://api.botframework.com/.default", connection.ConnectionSettings.Scopes);
    }

    [Fact]
    public async Task Same_tenant_sre_mode_still_queues_investigations()
    {
        using var fixture = new Fixture(cross: false, backend: "sre");
        var activity = Message();
        activity.Conversation.TenantId = TenantB;
        activity.ChannelData = null;
        Assert.IsType<OkResult>(await fixture.Request(activity, fixture.Token()));
        Assert.Equal("sre", Assert.Single(fixture.Queue.Jobs).Operation);
        Assert.Contains("Investigation queued", Assert.Single(fixture.Replies).Text);
    }

    [Fact]
    public void Missing_user_configuration_denies_everyone_and_missing_identity_fails_startup()
    {
        var config = Settings();
        config["TEAMS_ALLOWED_USERS"] = "";
        Assert.Null(new TeamsAuthorization(new BridgeOptions(new ConfigurationBuilder().AddInMemoryCollection(config).Build()))
            .Authorize(Message()));
        config["MicrosoftAppId"] = "";
        Assert.Throws<InvalidOperationException>(() => new BridgeOptions(new ConfigurationBuilder().AddInMemoryCollection(config).Build()));
    }

    [Fact]
    public void Conversation_job_keys_are_isolated_by_tenant_user_bot_and_activity()
    {
        var original = JobIdentity.Create(TenantA, UserA, AppId, "conversation", "activity");
        Assert.NotEqual(original, JobIdentity.Create(TenantB, UserA, AppId, "conversation", "activity"));
        Assert.NotEqual(original, JobIdentity.Create(TenantA, Uami, AppId, "conversation", "activity"));
        Assert.NotEqual(original, JobIdentity.Create(TenantA, UserA, Uami, "conversation", "activity"));
        Assert.NotEqual(original, JobIdentity.Create(TenantA, UserA, AppId, "conversation", "another-activity"));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly RSA _rsa = RSA.Create(2048);
        public ServiceProvider Services { get; }
        public MemoryQueue Queue { get; } = new();
        public MemoryReceipts Receipts { get; } = new();
        public List<IActivity> Replies { get; } = [];
        public int FactoryCalls { get; private set; }
        public InvestigationWorker Worker => new(Services, Services.GetRequiredService<IProactiveMessenger>(),
            Services.GetRequiredService<TeamsAuthorization>(), NullLogger<InvestigationWorker>.Instance);

        public Fixture(bool cross = true, bool endorse = true, string backend = "echo")
        {
            var settings = Settings(cross);
            settings["BRIDGE_BACKEND"] = backend;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddLogging();
            services.AddBridge(configuration);
            services.AddSingleton<IInvestigationQueue>(Queue);
            services.AddSingleton<IReplyReceiptStore>(Receipts);
            var conversations = new Mock<IConversations>();
            void Record(IActivity activity, CancellationToken token) => Replies.Add(ProtocolJsonSerializer.CloneTo<Activity>(activity));
            conversations.Setup(x => x.SendToConversationAsync(It.IsAny<IActivity>(), It.IsAny<CancellationToken>()))
                .Callback((Action<IActivity, CancellationToken>)Record).ReturnsAsync(new ResourceResponse { Id = "reply" });
            conversations.Setup(x => x.ReplyToActivityAsync(It.IsAny<IActivity>(), It.IsAny<CancellationToken>()))
                .Callback((Action<IActivity, CancellationToken>)Record).ReturnsAsync(new ResourceResponse { Id = "reply" });
            var connector = new Mock<IConnectorClient>();
            connector.SetupGet(x => x.Conversations).Returns(conversations.Object);
            var factory = new Mock<IChannelServiceClientFactory>();
            factory.Setup(x => x.CreateConnectorClientAsync(It.IsAny<ITurnContext>(), It.IsAny<string>(),
                    It.IsAny<IList<string>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback(() => FactoryCalls++).ReturnsAsync(connector.Object);
            factory.Setup(x => x.CreateUserTokenClientAsync(It.IsAny<ClaimsIdentity>(), It.IsAny<bool?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Mock.Of<IUserTokenClient>());
            services.AddSingleton(factory.Object);
            var key = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(_rsa.ExportParameters(false)) { KeyId = "test-key" });
            key.AdditionalData["endorsements"] = new[] { endorse ? "msteams" : "directline" };
            var oidc = new OpenIdConnectConfiguration { Issuer = BotAuthentication.Issuer, JsonWebKeySet = new JsonWebKeySet() };
            oidc.JsonWebKeySet.Keys.Add(key);
            oidc.SigningKeys.Add(key);
            services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                // Test-only local metadata: production always uses Microsoft HTTPS metadata.
                options.Configuration = oidc;
            });
            Services = services.BuildServiceProvider();
        }

        public string Token(string? audience = null, string? issuer = null, bool expired = false,
            bool foreignKey = false, string? serviceUrl = null)
        {
            using var foreign = RSA.Create(2048);
            var key = new RsaSecurityKey(foreignKey ? foreign : _rsa) { KeyId = "test-key" };
            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Audience = audience ?? AppId, Issuer = issuer ?? BotAuthentication.Issuer,
                IssuedAt = DateTime.UtcNow.AddHours(-2), NotBefore = DateTime.UtcNow.AddHours(-2),
                Expires = DateTime.UtcNow.AddMinutes(expired ? -30 : 30),
                Claims = new Dictionary<string, object> { ["serviceurl"] = serviceUrl ?? ServiceUrl },
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
            });
        }

        public async Task<IActionResult> Request(Activity activity, string? token, bool spoofUser = false, string? body = null)
        {
            using var scope = Services.CreateScope();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Method = "POST";
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body ?? ProtocolJsonSerializer.ToJson(activity)));
            context.Request.ContentType = "application/json";
            if (token is not null) context.Request.Headers.Authorization = $"Bearer {token}";
            if (spoofUser) context.User = new ClaimsPrincipal(AgentClaims.CreateIdentity(AppId));
            return await new MessagesFunction(Services.GetRequiredService<AdapterWithErrorHandler>(),
                Services.GetRequiredService<IAgent>(), Services.GetRequiredService<TeamsAuthorization>()).Run(context.Request);
        }

        public void Dispose() { Services.Dispose(); _rsa.Dispose(); }
    }

    private sealed class MemoryQueue : IInvestigationQueue
    {
        public List<InvestigationJob> Jobs { get; } = [];
        public bool Fail { get; set; }
        public Task EnqueueAsync(InvestigationJob job, CancellationToken cancellationToken)
        {
            if (Fail) throw new IOException("simulated queue failure");
            Jobs.Add(ProtocolJsonSerializer.ToObject<InvestigationJob>(ProtocolJsonSerializer.ToJson(job)));
            return Task.CompletedTask;
        }
    }

    private sealed class MemoryReceipts : IReplyReceiptStore
    {
        public HashSet<string> Completed { get; } = [];
        public Task<DeliveryLease> AcquireAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(new DeliveryLease(id, Azure.ETag.All, Completed.Contains(id)));
        public Task CompleteAsync(DeliveryLease lease, CancellationToken cancellationToken)
        {
            Completed.Add(lease.CorrelationId);
            return Task.CompletedTask;
        }
    }
}
