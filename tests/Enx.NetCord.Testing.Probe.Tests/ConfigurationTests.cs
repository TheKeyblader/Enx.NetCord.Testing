using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Live;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class ConfigurationTests
{
    private sealed class MemoryStore(Dictionary<string, string> values) : IConfigurationStore
    {
        public Dictionary<string, string> Values { get; } = values;

        public int Saves { get; private set; }

        public ProbeConfiguration Load() =>
            ProbeConfiguration.FromPairs(Values.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value)));

        public void Save(IReadOnlyDictionary<string, string> values)
        {
            Saves++;
            foreach (var (key, value) in values)
            {
                Values[key] = value;
            }
        }
    }

    [Theory]
    [InlineData("Token")]
    [InlineData("token")]
    [InlineData("SecondBot:Token")]
    [InlineData("Discord:BotToken")]
    [InlineData("Users:Token")]
    public void FromPairs_TokenKey_IsRefusedWhateverItsValue(string key)
    {
        var error = Assert.Throws<ProbeConfigurationException>(() =>
            ProbeConfiguration.FromPairs([new(key, "anything"), new("ApplicationId", Ids.App)])
        );

        Assert.Contains("regenerate the token", error.Message);
        Assert.DoesNotContain("anything", error.Message);
    }

    [Fact]
    public void FromPairs_ValueWithTheShapeOfABotToken_IsRefusedWhateverItsKey()
    {
        var token = FakeTokens.Bot();

        var error = Assert.Throws<ProbeConfigurationException>(() => ProbeConfiguration.FromPairs([new("UserAgentUrl", token)]));

        Assert.Contains("'UserAgentUrl'", error.Message);
        Assert.Contains("bot token", error.Message);
        Assert.DoesNotContain(token, error.Message);
    }

    [Theory]
    [InlineData("aW50ZXJhY3Rpb246MTQ0NTAwMTEyMjMzNDQ1NTY2Nw")]
    [InlineData("https://discord.com/api/webhooks/100000000000000001/abcDEF123_-xyz789")]
    public void FromPairs_ValueWithTheShapeOfAnInteractionOrWebhookToken_IsRefused(string value)
    {
        Assert.Throws<ProbeConfigurationException>(() => ProbeConfiguration.FromPairs([new("Custom:Thing", value)]));
    }

    [Fact]
    public void FromPairs_UrlAndIdsThatLookNothingLikeATokenValue_AreAccepted()
    {
        var configuration = ProbeConfiguration.FromPairs([
            new("UserAgentUrl", "https://example.org/probe/1.0.0"),
            new("ApplicationId", Ids.App),
        ]);

        Assert.Equal("https://example.org/probe/1.0.0", configuration.UserAgentUrl);
    }

    [Fact]
    public void FromPairs_TokenKeyWithAnEmptyValue_IsStillRefused()
    {
        Assert.Throws<ProbeConfigurationException>(() => ProbeConfiguration.FromPairs([new("Token", "")]));
        Assert.Throws<ProbeConfigurationException>(() => ProbeConfiguration.FromPairs([new("Token", null)]));
    }

    [Theory]
    [InlineData("Guilds:G1", "not-an-id")]
    [InlineData("ApplicationId", "123")]
    [InlineData("Users:Operator", "12345678901234567890123")]
    public void FromPairs_MalformedId_IsRefused(string key, string value)
    {
        Assert.Throws<ProbeConfigurationException>(() => ProbeConfiguration.FromPairs([new(key, value)]));
    }

    [Theory]
    [InlineData("Guilds:G1")]
    [InlineData("guilds:G4")]
    public void FromPairs_TheGuildTheBotLeavesUnderAnotherKeyToo_IsRefused(string other)
    {
        var error = Assert.Throws<ProbeConfigurationException>(() =>
            ProbeConfiguration.FromPairs([new(other, Ids.G1), new("Guilds:G3", Ids.G1)])
        );

        Assert.Contains(other, error.Message);
        Assert.DoesNotContain(Ids.G1, error.Message);
    }

    [Fact]
    public void Configuration_ExposesTheWhitelistTheUsersAndTheAliases()
    {
        var configuration = Ids.Configuration();

        Assert.Equal([Ids.G1, Ids.G2], configuration.WhitelistedGuilds.Order());
        Assert.Equal([Ids.Operator, Ids.Second], configuration.ConfiguredUsers.Order());
        Assert.Equal(Ids.Operator, configuration.Operator);
        Assert.Equal(Ids.G1, configuration.Aliases["$G1"]);
        Assert.Equal(Ids.App, configuration.Aliases["$APP"]);
        Assert.Equal(ProbeConfiguration.DefaultUserAgentUrl, configuration.UserAgentUrl);
        Assert.Equal(["Users:Missing"], configuration.Missing(["Guilds:G1", "Users:Missing"]));
        Assert.DoesNotContain(Ids.G1, configuration.NonGuildIds);
    }

    [Fact]
    public void SessionGuard_OpenCodeVariable_RefusesTheLaunch()
    {
        var reason = SessionGuard.Evaluate(name => name == "OPENCODE_SESSION_ID" ? "ses_123" : null, inputRedirected: false);

        Assert.NotNull(reason);
        Assert.Contains("OPENCODE_SESSION_ID", reason);
        Assert.DoesNotContain("ses_123", reason);
    }

    [Fact]
    public void SessionGuard_RedirectedInput_RefusesTheLaunch()
    {
        Assert.NotNull(SessionGuard.Evaluate(_ => null, inputRedirected: true));
    }

    [Fact]
    public void SessionGuard_InteractiveTerminalOutsideAnAgent_Allows()
    {
        Assert.Null(SessionGuard.Evaluate(_ => null, inputRedirected: false));
        Assert.Null(SessionGuard.Evaluate(_ => string.Empty, inputRedirected: false));
    }

    [Fact]
    public void SessionGuard_Require_ThrowsTheRefusalThatMapsToExitCode2()
    {
        var error = Assert.Throws<ProbeRefusalException>(() => SessionGuard.Require(_ => "1", inputRedirected: false));

        Assert.NotEmpty(error.Message);
    }

    [Fact]
    public async Task Configure_AsksForEachKey_SavesOnlyTheAnswers_AndNeverAsksForAToken()
    {
        var store = new MemoryStore(new() { ["Guilds:G1"] = Ids.G1 });
        var answers = new string[ProbeConfiguration.KnownKeys.Count];
        answers[0] = Ids.App;
        answers[3] = Ids.G2;
        var console = new ScriptedConsole(answers);
        var services = TestServices.Create(console, store: store);

        var code = await ProbeApp.RunAsync(["configure"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Equal(Ids.App, store.Values["ApplicationId"]);
        Assert.Equal(Ids.G2, store.Values["Guilds:G2"]);
        Assert.Equal(Ids.G1, store.Values["Guilds:G1"]);
        Assert.Equal(ProbeConfiguration.KnownKeys.Count, console.Prompts.Count);
        Assert.DoesNotContain(console.Prompts, p =>
            p.Contains("token", StringComparison.OrdinalIgnoreCase) && !p.Contains("typed", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Contains("Guilds:G1", console.Prompts[1]);
        Assert.Contains("[set]", console.Prompts[1]);
    }

    [Fact]
    public async Task Configure_AnswerThatLooksLikeAToken_IsRefusedAndNothingIsSaved()
    {
        var store = new MemoryStore(new());
        var answers = new string[ProbeConfiguration.KnownKeys.Count];
        answers[0] = FakeTokens.Bot();
        var services = TestServices.Create(new ScriptedConsole(answers), store: store);

        var code = await ProbeApp.RunAsync(["configure"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task Configure_MalformedId_IsRefusedAndNothingIsSaved()
    {
        var store = new MemoryStore(new());
        var answers = new string[ProbeConfiguration.KnownKeys.Count];
        answers[1] = "not-an-id";
        var services = TestServices.Create(new ScriptedConsole(answers), store: store);

        var code = await ProbeApp.RunAsync(["configure"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task Configure_NothingTyped_ChangesNothing()
    {
        var store = new MemoryStore(new());
        var services = TestServices.Create(new ScriptedConsole(new string[ProbeConfiguration.KnownKeys.Count]), store: store);

        var code = await ProbeApp.RunAsync(["configure"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Equal(0, store.Saves);
    }
}
