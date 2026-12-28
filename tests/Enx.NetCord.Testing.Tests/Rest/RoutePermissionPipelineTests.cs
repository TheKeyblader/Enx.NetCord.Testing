using System.Net;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.Rest.Users;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary>
/// The permissions of the routes (M4-REST-05A, ADR 0019, § 2), through the real NetCord <see cref="RestClient"/>: the channel access of every
/// channel route, the permission a binding declares, and the filter of the channel list. Proved on pins and the typing indicator.
/// </summary>
public sealed class RoutePermissionPipelineTests
{
    private const string TypingKey = "POST /channels/{channel_id}/typing";

    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(FakeDiscord Discord, RestClient Rest, SeededGuild Guild, SeededTextChannel General) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Rest.Dispose();
            await Discord.DisposeAsync();
        }
    }

    // A bot with what @everyone grants: no managed role.
    private static Fixture Plain(Permissions everyone, FakeDiscordOptions? options = null)
    {
        var discord = FakeDiscord.Create(options);
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        guild.SetRolePermissions(guild.Id, everyone);
        return new Fixture(discord, discord.CreateRestClient(), guild, general);
    }

    private static async Task AssertRefusedAsync(HttpStatusCode status, int code, Func<Task> call)
    {
        var exception = await Assert.ThrowsAsync<RestException>(call);
        Assert.Equal((status, code), (exception.StatusCode, exception.Error!.Code));
    }

    private static Task Missing(Func<Task> call) => AssertRefusedAsync(HttpStatusCode.Forbidden, 50013, call);

    private static Task NoAccess(Func<Task> call) => AssertRefusedAsync(HttpStatusCode.Forbidden, 50001, call);

    private static bool IsPinned(Fixture f, ulong messageId) => f.Discord.State.FindMessage(f.General.Id, messageId)!.Pinned;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity("PUT /channels/{channel_id}/messages/pins/{message_id}")]
    [Parity("DELETE /channels/{channel_id}/messages/pins/{message_id}")]
    public async Task PinOrUnpin_WithoutPinMessages_Returns50013BeforeTheMessageAndChangesNothing(bool pin)
    {
        await using var f = Plain(Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.ManageMessages);
        var message = f.General.Message("hello", f.Discord.ApplicationId, options: new() { Pinned = !pin });
        Task Call(ulong messageId) =>
            pin
                ? f.Rest.PinMessageAsync(f.General.Id, messageId, cancellationToken: Ct)
                : f.Rest.UnpinMessageAsync(f.General.Id, messageId, cancellationToken: Ct);

        await Missing(() => Call(message));
        await Missing(() => Call(1)); // the permission precedes the existence of the message

        Assert.Equal(!pin, IsPinned(f, message));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity("PUT /channels/{channel_id}/messages/pins/{message_id}")]
    [Parity("DELETE /channels/{channel_id}/messages/pins/{message_id}")]
    public async Task PinOrUnpin_WithPinMessages_Succeeds(bool pin)
    {
        await using var f = Plain(Permissions.ViewChannel | Permissions.PinMessages);
        var message = f.General.Message("hello", f.Discord.ApplicationId, options: new() { Pinned = !pin });

        await (
            pin
                ? f.Rest.PinMessageAsync(f.General.Id, message, cancellationToken: Ct)
                : f.Rest.UnpinMessageAsync(f.General.Id, message, cancellationToken: Ct)
        );

        Assert.Equal(pin, IsPinned(f, message));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    [Parity("GET /channels/{channel_id}/messages/pins")]
    public async Task GetChannelPins_WithoutReadMessageHistory_IsEmpty(bool readsHistory, int expected)
    {
        var everyone = Permissions.ViewChannel | (readsHistory ? Permissions.ReadMessageHistory : 0);
        await using var f = Plain(everyone);
        f.General.Message("hello", f.Discord.ApplicationId, options: new() { Pinned = true });

        var pins = await f.Rest.GetChannelPinsAsync(f.General.Id, cancellationToken: Ct).ToListAsync(Ct);

        Assert.Equal(expected, pins.Count);
    }

    [Fact]
    [Parity(TypingKey)]
    public async Task TriggerTyping_WithoutSendMessages_Returns50013AndPublishesNothing()
    {
        await using var f = Plain(Permissions.ViewChannel);
        using var subscription = f.Discord.State.SubscribeGateway();

        await Missing(() => f.Rest.TriggerTypingAsync(f.General.Id, cancellationToken: Ct));

        Assert.False(subscription.Reader.TryRead(out _));
    }

    [Fact]
    [Parity(TypingKey)]
    public async Task TriggerTyping_InADirectMessage_AsksNoPermission()
    {
        await using var discord = FakeDiscord.Create();
        var channel = discord.Seed.DMChannel(discord.Seed.User("alice"));
        using var rest = discord.CreateRestClient();

        await rest.TriggerTypingAsync(channel.Id, cancellationToken: Ct);
    }

    [Fact]
    [Parity(TypingKey)]
    public async Task TriggerTyping_BotInTimeout_KeepsOnlyViewingAndReadingHistory()
    {
        await using var f = Plain(Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.SendMessages);
        f.General.Message("hello", f.Discord.ApplicationId, options: new() { Pinned = true });
        f.Guild.SetMemberTimeout(f.Discord.ApplicationId, TimeSpan.FromHours(1));

        await Missing(() => f.Rest.TriggerTypingAsync(f.General.Id, cancellationToken: Ct));
        Assert.Single(await f.Rest.GetChannelPinsAsync(f.General.Id, cancellationToken: Ct).ToListAsync(Ct));
    }

    [Fact]
    [Parity(TypingKey)]
    public async Task TriggerTyping_RefusedPermission_DoesNotConsumeAnInterceptRule()
    {
        await using var f = Plain(Permissions.ViewChannel);
        using var rule = f.Discord.Rest.Intercept(TypingKey, RestEffect.Error(HttpStatusCode.InternalServerError));

        await Missing(() => f.Rest.TriggerTypingAsync(f.General.Id, cancellationToken: Ct));
        f.Guild.SetRolePermissions(f.Guild.Id, Permissions.ViewChannel | Permissions.SendMessages);

        var injected = await Assert.ThrowsAsync<RestException>(() => f.Rest.TriggerTypingAsync(f.General.Id, cancellationToken: Ct));
        Assert.Equal(HttpStatusCode.InternalServerError, injected.StatusCode);
    }

    [Fact]
    [Parity(TypingKey)]
    public async Task TriggerTyping_PermissionRemovedDuringADelay_IsJudgedAgainByTheOperation()
    {
        var clock = new FakeTimeProvider(RestTestHarness.Start);
        var armed = new TimerProbe(clock);
        await using var f = Plain(Permissions.ViewChannel | Permissions.SendMessages, new FakeDiscordOptions { TimeProvider = armed });
        using var rule = f.Discord.Rest.Intercept(TypingKey, RestEffect.Delay(TimeSpan.FromSeconds(1)));

        var call = Missing(() => f.Rest.TriggerTypingAsync(f.General.Id, cancellationToken: Ct));
        await armed.Armed.WaitAsync(Guard, Ct);
        f.Guild.SetRolePermissions(f.Guild.Id, Permissions.ViewChannel);
        clock.Advance(TimeSpan.FromSeconds(1));

        await call.WaitAsync(Guard, Ct);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity("PUT /channels/{channel_id}/messages/pins/{message_id}")]
    [Parity("DELETE /channels/{channel_id}/messages/pins/{message_id}")]
    public async Task PinOrUnpin_PermissionRemovedDuringADelay_IsJudgedAgainByTheOperationAndChangesNothing(bool pin)
    {
        var clock = new FakeTimeProvider(RestTestHarness.Start);
        var armed = new TimerProbe(clock);
        await using var f = Plain(Permissions.ViewChannel | Permissions.PinMessages, new FakeDiscordOptions { TimeProvider = armed });
        var message = f.General.Message("hello", f.Discord.ApplicationId, options: new() { Pinned = !pin });
        var key = $"{(pin ? "PUT" : "DELETE")} /channels/{{channel_id}}/messages/pins/{{message_id}}";
        using var rule = f.Discord.Rest.Intercept(key, RestEffect.Delay(TimeSpan.FromSeconds(1)));

        var call = Missing(() =>
            pin
                ? f.Rest.PinMessageAsync(f.General.Id, message, cancellationToken: Ct)
                : f.Rest.UnpinMessageAsync(f.General.Id, message, cancellationToken: Ct)
        );
        await armed.Armed.WaitAsync(Guard, Ct);
        f.Guild.SetRolePermissions(f.Guild.Id, Permissions.ViewChannel);
        clock.Advance(TimeSpan.FromSeconds(1));

        await call.WaitAsync(Guard, Ct);
        Assert.Equal(!pin, IsPinned(f, message));
    }

    [Fact]
    public async Task ChannelRoutes_WithoutViewChannel_Return50001()
    {
        await using var f = Plain(Permissions.SendMessages | Permissions.ReadMessageHistory);
        var message = f.General.Message("hello", f.Discord.ApplicationId);
        var channel = f.General.Id;

        await NoAccess(() => f.Rest.GetChannelAsync(channel, cancellationToken: Ct));
        await NoAccess(() => f.Rest.ModifyGuildChannelAsync(channel, options => options.Name = "x", cancellationToken: Ct));
        await NoAccess(() => f.Rest.DeleteChannelAsync(channel, cancellationToken: Ct));
        await NoAccess(() => f.Rest.GetMessageAsync(channel, message, cancellationToken: Ct));
        await NoAccess(() => f.Rest.SendMessageAsync(channel, "hi", cancellationToken: Ct));
        await NoAccess(async () => await f.Rest.GetMessagesAsync(channel).ToListAsync(Ct));
        await NoAccess(async () => await f.Rest.GetChannelPinsAsync(channel, cancellationToken: Ct).ToListAsync(Ct));
        await NoAccess(() => f.Rest.PinMessageAsync(channel, message, cancellationToken: Ct));
        await NoAccess(() => f.Rest.TriggerTypingAsync(channel, cancellationToken: Ct));
        await NoAccess(() => f.Rest.AddMessageReactionAsync(channel, message, "👍", cancellationToken: Ct));
        await NoAccess(async () => await f.Rest.GetMessageReactionsAsync(channel, message, "👍").ToListAsync(Ct));
        await NoAccess(() => f.Rest.GetChannelWebhooksAsync(channel, cancellationToken: Ct));
        await NoAccess(() => f.Rest.GetGuildChannelInvitesAsync(channel, cancellationToken: Ct));

        Assert.NotNull(f.Discord.State.FindChannel(channel));
    }

    [Fact]
    public async Task ChannelRoutes_AdministratorBot_IgnoresTheEveryonePermissions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        guild.SetRolePermissions(guild.Id, 0);
        using var rest = discord.CreateRestClient();

        await rest.TriggerTypingAsync(general.Id, cancellationToken: Ct);
        Assert.Equal(general.Id, (await rest.GetChannelAsync(general.Id, cancellationToken: Ct)).Id);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/channels")]
    public async Task GetGuildChannels_WithoutViewChannel_OmitsEveryChannel()
    {
        await using var f = Plain(Permissions.SendMessages);
        var category = f.Guild.Category("category");
        category.TextChannel("child");

        Assert.Empty(await f.Rest.GetGuildChannelsAsync(f.Guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/channels")]
    [Parity("GET /channels/{channel_id}")]
    public async Task GetGuildChannels_VoiceChannelWithoutConnect_IsListedButNotAccessible()
    {
        await using var f = Plain(Permissions.ViewChannel);
        var voice = f.Guild.VoiceChannel("voice");

        var listed = await f.Rest.GetGuildChannelsAsync(f.Guild.Id, cancellationToken: Ct);

        Assert.Equal([f.General.Id, voice.Id], listed.Select(channel => channel.Id));
        await NoAccess(() => f.Rest.GetChannelAsync(voice.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/channels")]
    [Parity("GET /channels/{channel_id}")]
    public async Task GetGuildChannels_VoiceChannelTheBotIsConnectedTo_IsListedWithItsCategoryAndAccessible()
    {
        await using var f = Plain(0);
        var category = f.Guild.Category("category");
        var voice = category.VoiceChannel("voice");
        category.TextChannel("hidden");
        var joined = f.Discord.State.SetVoiceState(
            StateCaller.Fixture,
            new SetVoiceStateInput(f.Guild.Id, f.Discord.ApplicationId, voice.Id, SelfMute: false, SelfDeaf: false, "session")
        );
        Assert.True(joined.IsSuccess);

        var listed = await f.Rest.GetGuildChannelsAsync(f.Guild.Id, cancellationToken: Ct);

        Assert.Equal([category.Id, voice.Id], listed.Select(channel => channel.Id));
        Assert.Equal(voice.Id, (await f.Rest.GetChannelAsync(voice.Id, cancellationToken: Ct)).Id);
        await Missing(() => f.Rest.TriggerTypingAsync(voice.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(TypingKey)]
    public async Task TriggerTyping_GuildWithoutTheBot_Returns50001NotAPermissionError()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("general");
        using var rest = discord.CreateRestClient();

        await NoAccess(() => rest.TriggerTypingAsync(general.Id, cancellationToken: Ct));
    }

    [Fact]
    public async Task SeedGestures_WithoutAnyPermissionOfTheBot_AreNeverJudged()
    {
        await using var f = Plain(0);
        var alice = f.Guild.Member("alice");
        var message = f.General.Message("hello", alice);

        f.General.Typing(alice);
        f.General.Pin(message, alice);

        Assert.True(IsPinned(f, message));
    }
}
