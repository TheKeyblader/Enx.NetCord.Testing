using Enx.NetCord.Testing.State;
using Xunit;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// M3-04D: a reply keeps the author it cites and whether it asked to ping them, and the edits that rebuild its mentions read both, not the
/// replied-to message (hypothesis, UR-161).
/// </summary>
public sealed class ReplyEditStateTests
{
    private static AllowedMentionsValue Allowed(bool repliedUser) =>
        new(ParseUsers: true, ParseRoles: true, ParseEveryone: true, Users: [], Roles: [], RepliedUser: repliedUser);

    private static (FakeDiscord Discord, ulong Channel, ulong Alice, ulong Bob, ulong Question) SetUp()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        return (discord, general.Id, alice, bob, general.Message("question", alice));
    }

    private static IEnumerable<ulong> Edit(
        FakeDiscord discord,
        ulong channel,
        ulong message,
        string content,
        AllowedMentionsValue? allowed = null
    ) =>
        discord
            .State.EditMessage(
                StateCaller.Fixture,
                new EditMessageInput(channel, message, ChangeContent: true, Content: content, AllowedMentions: allowed)
            )
            .ValueOrThrow()
            .MentionUserIds.AsEnumerable();

    [Theory]
    [InlineData(null, false, true)]
    [InlineData(null, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public async Task EditMessage_Reply_MentionsTheAuthorItAskedToPing(bool? repliedUser, bool targetDeleted, bool pinged)
    {
        var (discord, channel, alice, bob, question) = SetUp();
        await using var _ = discord;
        var reply = discord
            .State.CreateMessage(
                StateCaller.Fixture,
                new CreateMessageInput(
                    channel,
                    bob,
                    "answer",
                    Reference: new MessageReferenceInput(question, null, true),
                    AllowedMentions: repliedUser is { } value ? Allowed(value) : null
                )
            )
            .ValueOrThrow();
        if (targetDeleted)
        {
            discord.State.DeleteMessage(StateCaller.Fixture, channel, question).ValueOrThrow();
        }

        ulong[] expected = pinged ? [alice] : [];
        Assert.Equal(expected, reply.MentionUserIds);
        Assert.Equal(expected, Edit(discord, channel, reply.Id, "edited"));

        // The allowed mentions of an edit decide alone, and do not change what the reply was created with.
        Assert.Equal([alice], Edit(discord, channel, reply.Id, "louder", Allowed(true)));
        Assert.Empty(Edit(discord, channel, reply.Id, "quieter", Allowed(false)));
        Assert.Equal(expected, Edit(discord, channel, reply.Id, "again"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("forward")]
    [InlineData("plain")]
    public async Task EditMessage_MessageThatIsNoReply_MentionsOnlyItsContent(string kind)
    {
        var (discord, channel, _, bob, question) = SetUp();
        await using var _ = discord;
        var reference = kind switch
        {
            "missing" => new MessageReferenceInput(4242, null, FailIfNotExists: false),
            "forward" => new MessageReferenceInput(question, channel, true, FakeDiscordState.ForwardReferenceType),
            _ => null,
        };
        var message = discord
            .State.CreateMessage(
                StateCaller.Fixture,
                new CreateMessageInput(channel, bob, kind == "forward" ? string.Empty : "hello", Reference: reference)
            )
            .ValueOrThrow();

        // Even a replied_user that allows it has no one to mention.
        Assert.Empty(Edit(discord, channel, message.Id, "edited"));
        Assert.Empty(Edit(discord, channel, message.Id, "louder", Allowed(true)));
    }
}
