using System.Net;
using System.Text;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Initial responses through the inline entry of the <c>Http</c> transport (ADR 0007, § 3 to 6): the same reader and the same state mutation as
/// the REST callback route, whose handler registration is still pending.
/// </summary>
public sealed class InteractionCallbackTests
{
    private static readonly InteractionExecutionOptions Http = new() { Transport = InteractionTransport.Http };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (FakeDiscord Discord, ulong Guild, ulong Channel, ulong Alice) Seed(FakeDiscordOptions? options = null)
    {
        var discord = FakeDiscord.Create(options);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        return (discord, guild.Id, general.Id, alice);
    }

    private static Task<InteractionResult> RespondAsync(
        FakeDiscord discord,
        ulong user,
        ulong channel,
        InteractionCallbackProperties callback
    ) =>
        discord
            .Interactions.SlashCommand("ping", user, channel)
            .ExecuteAsync(async i => Assert.Null(await i.SendResponseAsync(callback, cancellationToken: Ct)), Http, Ct);

    [Fact]
    [Parity("callback:4")]
    [Parity("harness:direct-http-transport")]
    public async Task ExecuteAsync_MessageCallback_CreatesAChannelMessageAuthoredByTheBot()
    {
        var (discord, guild, channel, alice) = Seed();
        await using var _ = discord;
        using var subscription = discord.State.SubscribeGateway();
        using var rest = discord.CreateRestClient();

        var result = await RespondAsync(
            discord,
            alice,
            channel,
            InteractionCallback.Message(
                new InteractionMessageProperties { Content = $"hi <@{alice}>", Embeds = [new EmbedProperties { Title = "card" }] }
            )
        );

        var callback = result.Callback!;
        Assert.Equal(InteractionCallbackType.Message, callback.Type);
        Assert.Equal((false, false, InteractionCallbackEntry.Inline), (callback.IsDeferred, callback.IsEphemeral, callback.Entry));
        Assert.Equal($"hi <@{alice}>", callback.Data!.Value.GetProperty("content").GetString());
        var response = result.Response!;
        Assert.Equal($"hi <@{alice}>", response.Content);
        Assert.Equal(discord.ApplicationId, response.Author.Id);
        Assert.Equal(channel, response.ChannelId);
        Assert.Equal("card", Assert.Single(response.Embeds).Title);
        Assert.Equal(alice, Assert.Single(response.MentionedUsers).Id);
        Assert.Equal(MessageType.ApplicationCommand, response.Type);
        Assert.Null(result.Modal);
        Assert.Null(result.AutocompleteChoices);
        Assert.Empty(result.RejectedCallbacks);

        // A real message of the channel: readable by the channel routes, published as MESSAGE_CREATE material.
        Assert.Equal(response.Content, (await rest.GetMessageAsync(channel, response.Id, cancellationToken: Ct)).Content);
        var created = Assert.IsType<MessageCreated>(Drain(subscription).Last());
        Assert.Equal(response.Id, created.Message.Id);
        Assert.Equal(guild, created.Message.GuildId);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("rule:ephemeral")]
    public async Task ExecuteAsync_EphemeralMessageCallback_KeepsTheMessageOutOfTheChannel()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var subscription = discord.State.SubscribeGateway();
        using var rest = discord.CreateRestClient();

        var result = await RespondAsync(
            discord,
            alice,
            channel,
            InteractionCallback.Message(new InteractionMessageProperties { Content = "secret", Flags = MessageFlags.Ephemeral })
        );

        Assert.True(result.Callback!.IsEphemeral);
        var response = result.Response!;
        Assert.Equal("secret", response.Content);
        Assert.True(response.Flags.HasFlag(MessageFlags.Ephemeral));
        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.GetMessageAsync(channel, response.Id, cancellationToken: Ct));
        Assert.Equal(10008, unknown.Error!.Code);
        Assert.Empty(await rest.GetMessagesAsync(channel).ToListAsync(Ct));

        // The fact carries the EPHEMERAL flag: the Gateway (M3-03) does not dispatch it.
        var created = Assert.IsType<MessageCreated>(Drain(subscription).Last());
        Assert.Equal(64, created.Message.Flags & 64);
    }

    [Fact]
    [Parity("callback:5")]
    public async Task ExecuteAsync_DeferredMessageCallback_CreatesALoadingMessage()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;

        var visible = await RespondAsync(discord, alice, channel, InteractionCallback.DeferredMessage());
        var hidden = await RespondAsync(
            discord,
            alice,
            channel,
            InteractionCallback.DeferredMessage(MessageFlags.Ephemeral | MessageFlags.SuppressNotifications)
        );

        Assert.True(visible.Callback!.IsDeferred);
        Assert.False(visible.Callback.IsEphemeral);
        Assert.Equal(MessageFlags.Loading, visible.Response!.Flags);
        Assert.Equal(string.Empty, visible.Response.Content);
        Assert.True(hidden.Callback!.IsEphemeral);

        // Only EPHEMERAL is kept by a defer (receiving-and-responding.mdx:304).
        Assert.Equal(MessageFlags.Loading | MessageFlags.Ephemeral, hidden.Response!.Flags);
    }

    [Fact]
    [Parity("callback:9")]
    public async Task ExecuteAsync_ModalCallback_ShowsTheModalWithoutAMessage()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;

        var result = await RespondAsync(
            discord,
            alice,
            channel,
            InteractionCallback.Modal(
                new ModalProperties(
                    "feedback",
                    "Your feedback",
                    [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))]
                )
            )
        );

        Assert.Equal(InteractionCallbackType.Modal, result.Callback!.Type);
        var modal = result.Modal!;
        Assert.Equal(("feedback", "Your feedback"), (modal.CustomId, modal.Title));
        Assert.Equal(1, modal.Components.GetArrayLength());
        Assert.Null(result.Response);
    }

    [Fact]
    [Parity("callback:12")]
    public async Task ExecuteAsync_LaunchActivityCallback_AcknowledgesWithoutAMessage()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var subscription = discord.State.SubscribeGateway();

        var result = await RespondAsync(discord, alice, channel, InteractionCallback.LaunchActivity);

        Assert.Equal(InteractionCallbackType.LaunchActivity, result.Callback!.Type);
        Assert.Null(result.Response);
        Assert.IsType<InteractionCreated>(Assert.Single(Drain(subscription)));
    }

    [Theory]
    [Parity("callback:1")]
    [Parity("callback:6")]
    [Parity("callback:7")]
    [Parity("rule:callback-type")]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(7)]
    public async Task ExecuteAsync_CallbackTypeNotAllowedForASlashCommand_IsRefusedWith50035(int type)
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var callback = type switch
        {
            1 => InteractionCallback.Pong,
            6 => InteractionCallback.DeferredModifyMessage,
            _ => (InteractionCallbackProperties)InteractionCallback.ModifyMessage(m => m.Content = "edited"),
        };

        var result = await RespondAsync(discord, alice, channel, callback);

        Assert.Null(result.Callback);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(
            ((InteractionCallbackType?)type, HttpStatusCode.BadRequest, 50035, InteractionCallbackEntry.Inline),
            (rejected.Type, rejected.StatusCode, rejected.ErrorCode, rejected.Entry)
        );
    }

    [Fact]
    [Parity("callback:8")]
    [Parity("rule:callback-type")]
    public async Task ExecuteAsync_AutocompleteResultToASlashCommand_IsRefusedWith50035()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;

        var result = await RespondAsync(
            discord,
            alice,
            channel,
            InteractionCallback.Autocomplete([new ApplicationCommandOptionChoiceProperties("one", "1")])
        );

        Assert.Null(result.Callback);
        Assert.Null(result.AutocompleteChoices);
        Assert.Equal(50035, Assert.Single(result.RejectedCallbacks).ErrorCode);
    }

    [Fact]
    [Parity("rule:3s-deadline")]
    [Parity("10062")]
    public async Task ExecuteAsync_ClockAdvancedThreeSecondsBeforeTheResponse_IsRefusedWith10062()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        var (discord, _, channel, alice) = Seed(new FakeDiscordOptions { TimeProvider = clock });
        await using var _ = discord;

        var late = await discord
            .Interactions.SlashCommand("slow", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    clock.Advance(TimeSpan.FromSeconds(3));
                    Assert.Null(await i.SendResponseAsync(InteractionCallback.Message("too late"), cancellationToken: Ct));
                },
                Http,
                Ct
            );

        Assert.Null(late.Callback);
        Assert.Null(late.Response);
        var missed = Assert.Single(late.RejectedCallbacks);
        Assert.Equal(
            (10062, HttpStatusCode.NotFound, InteractionCallbackEntry.Inline),
            (missed.ErrorCode, missed.StatusCode, missed.Entry)
        );
        Assert.Equal(TimeSpan.FromSeconds(3), missed.Elapsed);
    }

    [Fact]
    [Parity("rule:3s-deadline")]
    public async Task ExecuteAsync_ResponseJustBeforeTheDeadline_IsAccepted()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        var (discord, _, channel, alice) = Seed(new FakeDiscordOptions { TimeProvider = clock });
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("slow", alice, channel)
            .ExecuteAsync(
                i =>
                {
                    clock.Advance(TimeSpan.FromSeconds(3) - TimeSpan.FromTicks(1));
                    return i.SendResponseAsync(InteractionCallback.Message("just in time"), cancellationToken: Ct);
                },
                Http,
                Ct
            );

        Assert.Equal("just in time", result.Response!.Content);
    }

    [Fact]
    [Parity("harness:direct-http-transport")]
    public async Task ExecuteAsync_SecondInlineResponse_ThrowsAndKeepsTheFirst()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("first"), cancellationToken: Ct);
                    await Assert.ThrowsAsync<InvalidOperationException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message("second"), cancellationToken: Ct)
                    );
                },
                Http,
                Ct
            );

        Assert.Equal("first", result.Response!.Content);
        Assert.Empty(result.RejectedCallbacks);
    }

    [Fact]
    [Parity("50006")]
    public async Task ExecuteAsync_EmptyMessageCallback_IsRefusedWith50006()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;

        var result = await RespondAsync(discord, alice, channel, InteractionCallback.Message(new InteractionMessageProperties()));

        Assert.Null(result.Callback);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(
            (InteractionCallbackType.Message, HttpStatusCode.BadRequest, 50006),
            (rejected.Type, rejected.StatusCode, rejected.ErrorCode)
        );
    }

    [Fact]
    [Parity("50035")]
    public async Task ExecuteAsync_ContentLongerThan2000_IsRefusedWith50035()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;

        var result = await RespondAsync(discord, alice, channel, InteractionCallback.Message(new string('a', 2001)));

        Assert.Equal(50035, Assert.Single(result.RejectedCallbacks).ErrorCode);
        Assert.Null(result.Response);
    }

    [Fact]
    [Parity("callback:4")]
    public async Task ExecuteAsync_MessageCallbackWithAFile_ReadsTheMultipartBody()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("hello"));

        var result = await RespondAsync(
            discord,
            alice,
            channel,
            InteractionCallback.Message(
                new InteractionMessageProperties { Content = "see file", Attachments = [new AttachmentProperties("hello.txt", stream)] }
            )
        );

        var attachment = Assert.Single(result.Response!.Attachments);
        Assert.Equal(("hello.txt", 5), (attachment.FileName, attachment.Size));
        Assert.Equal("see file", result.Callback!.Data!.Value.GetProperty("content").GetString());
    }
}
