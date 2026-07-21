using Microsoft.Bot.Schema;
using Newtonsoft.Json.Linq;
using SreAgentTeamsBridge.Bot;
using Xunit;

namespace SreAgentTeamsBridge.Tests;

public sealed class SreAgentBotTests
{
    [Fact]
    public void RemoveBotMention_StripsLeadingTeamsMarkupWhenMentionIdDiffersFromRecipient()
    {
        var mention = new Mention
        {
            Mentioned = new ChannelAccount("mentioned-bot-id"),
            Text = "@SRE-Agent-Bot"
        };
        var activity = new Activity
        {
            Text = "<at>SRE-Agent-Bot</at> /subscribe-alerts",
            Recipient = new ChannelAccount("recipient-bot-id"),
            Entities =
            [
                new Entity
                {
                    Type = "mention",
                    Properties = JObject.FromObject(mention)
                }
            ]
        };

        var prompt = SreAgentBot.RemoveBotMention(activity).Trim();

        Assert.Equal("/subscribe-alerts", prompt);
    }
}