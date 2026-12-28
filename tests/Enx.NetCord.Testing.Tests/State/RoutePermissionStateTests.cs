using Enx.NetCord.Testing.State;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// The state operations judge the permission of their route again under their lock (ADR 0019, § 2): the pipeline judged it before, and
/// a role may have changed in between. These call them as <see cref="StateCaller.Bot"/> with no pipeline at all.
/// </summary>
public sealed class RoutePermissionStateTests
{
    private const ulong Permissions = (ulong)(global::NetCord.Permissions.ViewChannel | global::NetCord.Permissions.ReadMessageHistory);

    private static readonly ReactionEmoji Thumbs = new("👍", null);

    private sealed record World(FakeDiscordState State, ulong Bot, ulong Guild, ulong Channel, ulong Alice, ulong Message);

    // A bot that sees the channel and reads its history, and nothing more: no managed role, only what @everyone grants.
    private static World Arrange()
    {
        var state = NewState();
        var bot = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;
        var guild = state.CreateGuild(new CreateGuildInput("g", WithBot: true)).Value.Guild;
        state.UpdateGuildRole(StateCaller.Fixture, new UpdateRoleInput(guild.Id, guild.Id, Permissions: Permissions)).ValueOrThrow();
        var channel = state
            .CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, "general"))
            .Value.Id;
        var alice = state.CreateUser(new CreateUserInput("alice")).Id;
        var message = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel, alice, "hello")).Value.Id;
        state.AddReaction(StateCaller.Fixture, channel, message, Thumbs, alice).ValueOrThrow();
        state.AddReaction(StateCaller.Fixture, channel, message, Thumbs, bot).ValueOrThrow();
        return new World(state, bot, guild.Id, channel, alice, message);
    }

    private static StateFailureKind? Refusal<T>(StateResult<T> result) => result.IsSuccess ? null : result.Failure.Kind;

    private static StateFailureKind? Call(World w, string operation) =>
        operation switch
        {
            "UpdateGuild" => Refusal(w.State.UpdateGuild(StateCaller.Bot, new UpdateGuildInput(w.Guild, Name: "renamed"))),
            "CreateGuildEmoji" => Refusal(w.State.CreateGuildEmoji(StateCaller.Bot, new CreateGuildEmojiInput(w.Guild, "wave"))),
            "CreateGuildSticker" => Refusal(
                w.State.CreateGuildSticker(StateCaller.Bot, new CreateGuildStickerInput(w.Guild, "wave", null, "wave", Format: 1))
            ),
            "ListGuildWebhooks" => Refusal(w.State.ListGuildWebhooks(StateCaller.Bot, w.Guild)),
            "ListChannelWebhooks" => Refusal(w.State.ListChannelWebhooks(StateCaller.Bot, w.Channel)),
            "CreateWebhook" => Refusal(
                w.State.CreateWebhook(StateCaller.Bot, new CreateWebhookInput(w.Channel, w.Bot, "hook", AvatarHash: null))
            ),
            "ClearReactions" => Refusal(w.State.ClearReactions(StateCaller.Bot, w.Channel, w.Message)),
            "ClearEmojiReactions" => Refusal(w.State.ClearEmojiReactions(StateCaller.Bot, w.Channel, w.Message, Thumbs)),
            "RemoveReaction" => Refusal(w.State.RemoveReaction(StateCaller.Bot, w.Channel, w.Message, Thumbs, w.Alice)),
            "RemoveReaction by the ID of the bot" => Refusal(
                w.State.RemoveReaction(StateCaller.Bot, w.Channel, w.Message, Thumbs, w.Bot, byUserId: true)
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
        };

    public static TheoryData<string> Operations =>
        [
            "UpdateGuild",
            "CreateGuildEmoji",
            "CreateGuildSticker",
            "ListGuildWebhooks",
            "ListChannelWebhooks",
            "CreateWebhook",
            "ClearReactions",
            "ClearEmojiReactions",
            "RemoveReaction",
            "RemoveReaction by the ID of the bot",
        ];

    [Theory]
    [MemberData(nameof(Operations))]
    public void Operation_BotWithoutThePermission_ReturnsMissingPermissions(string operation)
    {
        var world = Arrange();

        Assert.Equal(StateFailureKind.MissingPermissions, Call(world, operation));
    }

    // The counterpart: the permission is all that stands in the way of each of these calls.
    [Theory]
    [MemberData(nameof(Operations))]
    public void Operation_BotWithThePermission_Succeeds(string operation)
    {
        var world = Arrange();
        var everyone = new UpdateRoleInput(world.Guild, world.Guild, Permissions: (ulong)global::NetCord.Permissions.Administrator);
        world.State.UpdateGuildRole(StateCaller.Fixture, everyone).ValueOrThrow();

        Assert.Null(Call(world, operation));
    }

    [Fact]
    public void RemoveReaction_OwnOneWithoutThePermission_Succeeds()
    {
        var w = Arrange();

        Assert.True(w.State.RemoveReaction(StateCaller.Bot, w.Channel, w.Message, Thumbs, w.Bot).Value);
    }
}
