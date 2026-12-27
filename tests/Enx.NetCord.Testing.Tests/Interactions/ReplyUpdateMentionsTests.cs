using System.Text;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// M3-04D: a component on a reply of the bot makes that reply the message of the interaction, so the callback 7 and the edit of <c>@original</c>
/// rebuild its mentions like the channel route: from the author the reply cites and the ping it asked for (hypothesis, UR-161).
/// </summary>
public sealed class ReplyUpdateMentionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [Parity("callback:7")]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    public async Task UpdateMessage_OfAReplyOfTheBot_KeepsItsPingChoice(bool ping, bool targetDeleted)
    {
        await using var discord = FakeDiscord.Create();
        var (general, alice, _, reply) = SeedReplyWithButton(discord, "pick one", ping, targetDeleted);
        using var rest = discord.CreateRestClient();
        RestMessage? updated = null;
        RestMessage? edited = null;

        await discord
            .Interactions.Button("go", alice, reply)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "picked"), cancellationToken: Ct);
                    updated = await rest.GetMessageAsync(general, reply, cancellationToken: Ct);
                    edited = await i.ModifyResponseAsync(m => m.Content = "confirmed", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        ulong[] expected = ping ? [alice] : [];
        Assert.Equal("picked", updated!.Content);
        Assert.Equal(expected, updated.MentionedUsers.Select(user => user.Id));
        Assert.Equal("confirmed", edited!.Content);
        Assert.Equal(expected, edited.MentionedUsers.Select(user => user.Id));
    }

    // The allowed mentions say the opposite of what the reply was created with, so that neither path can pass by ignoring them.
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [Parity("callback:7")]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    public async Task UpdateMessage_OfAReplyOfTheBotWithAllowedMentions_FollowsTheirRepliedUser(bool ping, bool targetDeleted)
    {
        await using var discord = FakeDiscord.Create();
        var (general, alice, _, reply) = SeedReplyWithButton(discord, "pick one", ping, targetDeleted);
        using var rest = discord.CreateRestClient();
        var opposite = new AllowedMentionsProperties { ReplyMention = !ping };
        RestMessage? updated = null;
        RestMessage? plain = null;
        RestMessage? edited = null;

        await discord
            .Interactions.Button("go", alice, reply)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m =>
                        {
                            m.Content = "picked";
                            m.AllowedMentions = opposite;
                        }),
                        cancellationToken: Ct
                    );
                    updated = await rest.GetMessageAsync(general, reply, cancellationToken: Ct);
                    plain = await i.ModifyResponseAsync(m => m.Content = "plain", cancellationToken: Ct);
                    edited = await i.ModifyResponseAsync(
                        m =>
                        {
                            m.Content = "confirmed";
                            m.AllowedMentions = opposite;
                        },
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );

        ulong[] asCreated = ping ? [alice] : [];
        ulong[] asAsked = ping ? [] : [alice];
        Assert.Equal(asAsked, updated!.MentionedUsers.Select(user => user.Id));
        Assert.Equal(asCreated, plain!.MentionedUsers.Select(user => user.Id));
        Assert.Equal(asAsked, edited!.MentionedUsers.Select(user => user.Id));
    }

    // message.mdx, « Edit Message »: the mentions are rebuilt when the content is edited, so a callback 7 that does not send it keeps them,
    // whatever it says of the allowed mentions.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity("callback:7")]
    public async Task UpdateMessage_WithoutContent_KeepsTheMentionsOfTheLastContentEdit(bool withAllowedMentions)
    {
        await using var discord = FakeDiscord.Create();
        var (general, alice, bob, reply) = SeedReplyWithButton(discord, "pick one", ping: true, targetDeleted: false);
        using var rest = discord.CreateRestClient();
        await rest.ModifyMessageAsync(
            general,
            reply,
            o =>
            {
                o.Content = $"<@{bob}> @everyone";
                o.AllowedMentions = AllowedMentionsProperties.None;
            },
            cancellationToken: Ct
        );

        await discord
            .Interactions.Button("go", alice, reply)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m =>
                        {
                            m.Components = [Row(new ButtonProperties("go", "Again", ButtonStyle.Primary))];
                            m.AllowedMentions = withAllowedMentions ? AllowedMentionsProperties.All : null;
                        }),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        var read = await rest.GetMessageAsync(general, reply, cancellationToken: Ct);

        Assert.Equal($"<@{bob}> @everyone", read.Content);
        Assert.Empty(read.MentionedUsers);
        Assert.False(read.MentionEveryone);
    }

    // NetCord never writes null: that body is sent by hand.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [Parity("callback:7")]
    public async Task UpdateMessage_WithAnEmptiedContent_KeepsOnlyTheRepliedAuthorTheReplyPinged(bool ping, bool sendsNull)
    {
        await using var discord = FakeDiscord.Create();
        var (general, alice, bob, reply) = SeedReplyWithButton(discord, "pick one", ping, targetDeleted: true);
        using var rest = discord.CreateRestClient();
        var named = await rest.ModifyMessageAsync(general, reply, o => o.Content = $"<@{bob}> @everyone", cancellationToken: Ct);

        await discord
            .Interactions.Button("go", alice, reply)
            .ExecuteAsync(
                async i =>
                {
                    if (!sendsNull)
                    {
                        await i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = string.Empty), cancellationToken: Ct);
                        return;
                    }

                    using var body = new StringContent("""{"type":7,"data":{"content":null}}""", Encoding.UTF8, "application/json");
                    await using var stream = await rest.SendRequestAsync(
                        HttpMethod.Post,
                        body,
                        $"/interactions/{i.Id}/{i.Token}/callback",
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );
        var read = await rest.GetMessageAsync(general, reply, cancellationToken: Ct);

        Assert.True(named.MentionEveryone);
        Assert.Contains(named.MentionedUsers, user => user.Id == bob);
        ulong[] expected = ping ? [alice] : [];
        Assert.Equal(string.Empty, read.Content);
        Assert.Equal(expected, read.MentionedUsers.Select(user => user.Id));
        Assert.False(read.MentionEveryone);
    }

    private static ActionRowProperties Row(params IActionRowComponentProperties[] components) => new(components);

    /// <summary>A reply of the bot, with a button, to a message of Alice; Bob is another member.</summary>
    private static (ulong Channel, ulong Alice, ulong Bob, ulong Reply) SeedReplyWithButton(
        FakeDiscord discord,
        string content,
        bool ping,
        bool targetDeleted
    )
    {
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var question = general.Message("question", alice);
        var reply = general.Message(
            content,
            discord.ApplicationId,
            options: new()
            {
                ReplyTo = question,
                MentionRepliedUser = ping,
                Components = [Row(new ButtonProperties("go", "Go", ButtonStyle.Primary))],
            }
        );
        if (targetDeleted)
        {
            general.DeleteMessage(question);
        }

        return (general.Id, alice, bob, reply);
    }
}
