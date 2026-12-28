using System.Net;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Reactions;

/// <summary>
/// The permissions of the reaction routes (M4-REST-05D, ADR 0019), through the real NetCord <see cref="RestClient"/>. The external emoji,
/// the emoji restricted to roles and the bot named by its ID are hypotheses (UR-200).
/// </summary>
public sealed class ReactionPermissionTests
{
    private const string Add = "PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me";
    private const string RemoveOwn = "DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me";
    private const string RemoveUser = "DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/{user_id}";
    private const string ClearEmoji = "DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}";
    private const string ClearAll = "DELETE /channels/{channel_id}/messages/{message_id}/reactions";

    private const Permissions Reader = Permissions.ViewChannel | Permissions.ReadMessageHistory;

    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task React(Fixture f, ulong messageId, ReactionEmojiProperties emoji) =>
        f.Rest.AddMessageReactionAsync(f.General.Id, messageId, emoji, cancellationToken: Ct);

    private static int ReactionCount(Fixture f, ulong messageId) =>
        f.Discord.State.FindMessage(f.General.Id, messageId)!.Reactions.Sum(reaction => reaction.NormalCount);

    [Fact]
    [Parity(Add)]
    [Parity("50013")]
    public async Task AddReaction_WithoutReadMessageHistory_Returns50013BeforeTheMessageEvenToJoinOne()
    {
        await using var f = Plain(Permissions.ViewChannel | Permissions.AddReactions);
        var alice = f.Guild.Member("alice");
        var message = f.General.Message("hello", alice);
        f.General.Reaction(message, "👍", alice);

        await Missing(() => React(f, message, "👍"));
        await Missing(() => React(f, 1, "👍")); // H2: the permission of the route precedes the existence of the message

        Assert.Equal(1, ReactionCount(f, message));
    }

    [Fact]
    [Parity(Add)]
    public async Task AddReaction_WithoutAddReactions_JoinsAReactionButStartsNone()
    {
        await using var f = Plain(Reader);
        var alice = f.Guild.Member("alice");
        var message = f.General.Message("hello", alice);
        f.General.Reaction(message, "👍", alice);

        await Missing(() => React(f, message, "🎉"));
        await React(f, message, "👍");
        await React(f, message, "👍"); // already there

        Assert.Equal(2, ReactionCount(f, message));
    }

    [Fact]
    [Parity(Add)]
    public async Task AddReaction_WithAddReactions_StartsOne()
    {
        await using var f = Plain(Reader | Permissions.AddReactions);
        var message = f.General.Message("hello", f.Discord.ApplicationId);

        await React(f, message, "🎉");

        Assert.Equal(1, ReactionCount(f, message));
    }

    [Fact]
    [Parity(Add)]
    [Parity("10014")]
    public async Task AddReaction_UnknownCustomEmojiWithoutAddReactions_Returns10014()
    {
        await using var f = Plain(Reader);
        var message = f.General.Message("hello", f.Discord.ApplicationId);

        // H2: what is named is looked up before the permission that depends on it.
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 10014, () => React(f, message, new("nope", 424242UL)));
    }

    [Fact]
    [Parity(Add)]
    public async Task AddReaction_EmojiOfAnotherGuildWithoutUseExternalEmojis_Returns50013()
    {
        await using var f = Plain(Reader | Permissions.AddReactions);
        var alice = f.Guild.Member("alice");
        var message = f.General.Message("hello", alice);
        var other = f.Discord.Seed.Guild("Other");
        var external = new ReactionEmojiProperties("away", other.Emoji("away"));
        var joined = new ReactionEmojiProperties("shared", other.Emoji("shared"));
        f.General.Reaction(message, $"shared:{joined.Id}", alice);

        await Missing(() => React(f, message, external));
        await React(f, message, joined); // joining a reaction takes nothing more (hypothesis)

        f.Grant(Reader | Permissions.AddReactions | Permissions.UseExternalEmojis);
        await React(f, message, external);

        Assert.Equal(3, ReactionCount(f, message));
    }

    [Fact]
    [Parity(Add)]
    public async Task AddReaction_EmojiOfTheGuildOrOfTheApplication_NeedsNoUseExternalEmojis()
    {
        await using var f = Plain(Reader | Permissions.AddReactions);
        var message = f.General.Message("hello", f.Discord.ApplicationId);
        var local = f.Guild.Emoji("local");
        var own = f.Discord.Seed.ApplicationEmoji("own");

        await React(f, message, new("local", local));
        await React(f, message, new("own", own));

        Assert.Equal(2, ReactionCount(f, message));
    }

    [Fact]
    [Parity(Add)]
    [Parity("30010")]
    public async Task AddReaction_TwentyFirstEmojiWithoutAddReactions_Returns50013NotTheLimit()
    {
        await using var f = Plain(Reader);
        var alice = f.Guild.Member("alice");
        var message = f.General.Message("hello", alice);
        for (var i = 0; i < 20; i++)
        {
            f.General.Reaction(message, char.ConvertFromUtf32(0x1F600 + i), alice);
        }

        await Missing(() => React(f, message, "🎉"));

        f.Grant(Reader | Permissions.AddReactions);
        await AssertRefusedAsync(HttpStatusCode.Forbidden, 30010, () => React(f, message, "🎉"));
    }

    // The managed role of the bot opens a restricted emoji like any other role it has.
    [Fact]
    [Parity(Add)]
    public async Task AddReaction_EmojiRestrictedToTheRoleOfTheBot_Succeeds()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var emoji = guild.Emoji("bots", options: new() { Roles = [guild.BotRoleId!.Value] });
        var message = general.Message("hello", discord.ApplicationId);
        using var rest = discord.CreateRestClient();

        await rest.AddMessageReactionAsync(general.Id, message, new("bots", emoji), cancellationToken: Ct);

        Assert.Single(discord.State.FindMessage(general.Id, message)!.Reactions);
    }

    [Fact]
    [Parity(Add)]
    [Parity("10014")]
    public async Task AddReaction_EmojiRestrictedToARole_IsUnknownUntilTheBotHasIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test"); // an administrator: no permission replaces the role (hypothesis)
        var general = guild.TextChannel("general");
        var role = guild.Role("vip");
        var emoji = guild.Emoji("vip", options: new() { Roles = [role, guild.Role("staff")] }); // one of them is enough
        var open = guild.Emoji("open", options: new() { Roles = [guild.Id] }); // @everyone: every member has it
        var message = general.Message("hello", discord.ApplicationId);
        using var rest = discord.CreateRestClient();

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 10014, () =>
            rest.AddMessageReactionAsync(general.Id, message, new("vip", emoji), cancellationToken: Ct)
        );
        await rest.AddMessageReactionAsync(general.Id, message, new("open", open), cancellationToken: Ct);

        guild.SetMemberRoles(discord.ApplicationId, [role]);
        await rest.AddMessageReactionAsync(general.Id, message, new("vip", emoji), cancellationToken: Ct);
    }

    [Fact]
    [Parity(Add)]
    public async Task AddReaction_BotInTimeout_JoinsAReactionButStartsNone()
    {
        await using var f = Plain(Reader | Permissions.AddReactions);
        var alice = f.Guild.Member("alice");
        var message = f.General.Message("hello", alice);
        f.General.Reaction(message, "👍", alice);
        f.Guild.SetMemberTimeout(f.Discord.ApplicationId, TimeSpan.FromHours(1));

        await Missing(() => React(f, message, "🎉")); // H8
        await React(f, message, "👍");
    }

    [Fact]
    [Parity(Add)]
    [Parity(ClearAll)]
    public async Task ReactionRoutes_BotOwnerOfTheGuild_NeedsNoPermission()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0);
        var general = guild.TextChannel("general");
        guild.SetRolePermissions(guild.Id, 0);
        var message = general.Message("hello", discord.ApplicationId);
        using var rest = discord.CreateRestClient();

        await rest.AddMessageReactionAsync(general.Id, message, "👍", cancellationToken: Ct);
        await rest.DeleteAllMessageReactionsAsync(general.Id, message, cancellationToken: Ct);
    }

    [Fact]
    [Parity(RemoveOwn)]
    [Parity(RemoveUser)]
    [Parity(ClearEmoji)]
    [Parity(ClearAll)]
    [Parity("50013")]
    public async Task RemovingReactions_WithoutManageMessages_OnlyRemovesTheOwnOne()
    {
        await using var f = Plain(Reader | Permissions.AddReactions);
        var alice = f.Guild.Member("alice");
        var message = f.General.Message("hello", alice);
        f.General.Reaction(message, "👍", alice);
        await React(f, message, "👍");

        await Missing(() => f.Rest.DeleteUserMessageReactionAsync(f.General.Id, message, "👍", alice, cancellationToken: Ct));
        await Missing(() => f.Rest.DeleteUserMessageReactionAsync(f.General.Id, 1, "👍", alice, cancellationToken: Ct));
        // Naming itself by {user_id} takes the permission too: only …/@me is free.
        await Missing(() =>
            f.Rest.DeleteUserMessageReactionAsync(f.General.Id, message, "👍", f.Discord.ApplicationId, cancellationToken: Ct)
        );
        await Missing(() => f.Rest.DeleteAllMessageReactionsForEmojiAsync(f.General.Id, message, "👍", cancellationToken: Ct));
        await Missing(() => f.Rest.DeleteAllMessageReactionsAsync(f.General.Id, message, cancellationToken: Ct));
        Assert.Equal(2, ReactionCount(f, message));

        await f.Rest.DeleteCurrentUserMessageReactionAsync(f.General.Id, message, "👍", cancellationToken: Ct);

        Assert.Equal(1, ReactionCount(f, message));
    }

    [Fact]
    [Parity(RemoveUser)]
    [Parity(ClearEmoji)]
    [Parity(ClearAll)]
    public async Task RemovingReactions_WithManageMessages_Succeeds()
    {
        await using var f = Plain(Reader | Permissions.ManageMessages);
        var alice = f.Guild.Member("alice");
        var message = f.General.Message("hello", alice);
        f.General.Reaction(message, "👍", alice);
        f.General.Reaction(message, "🎉", alice);
        f.General.Reaction(message, "👀", alice);

        await f.Rest.DeleteUserMessageReactionAsync(f.General.Id, message, "👍", alice, cancellationToken: Ct);
        await f.Rest.DeleteAllMessageReactionsForEmojiAsync(f.General.Id, message, "🎉", cancellationToken: Ct);
        await f.Rest.DeleteAllMessageReactionsAsync(f.General.Id, message, cancellationToken: Ct);

        Assert.Equal(0, ReactionCount(f, message));
    }

    [Fact]
    [Parity(RemoveOwn)]
    [Parity(RemoveUser)]
    [Parity(ClearEmoji)]
    [Parity(ClearAll)]
    [Parity("50001")]
    public async Task RemovingReactions_WithoutViewChannel_Returns50001()
    {
        await using var f = Plain(Permissions.ManageMessages | Permissions.ReadMessageHistory);
        var alice = f.Guild.Member("alice");
        var message = f.General.Message("hello", alice);

        await NoAccess(() => f.Rest.DeleteCurrentUserMessageReactionAsync(f.General.Id, message, "👍", cancellationToken: Ct));
        await NoAccess(() => f.Rest.DeleteUserMessageReactionAsync(f.General.Id, message, "👍", alice, cancellationToken: Ct));
        await NoAccess(() => f.Rest.DeleteAllMessageReactionsForEmojiAsync(f.General.Id, message, "👍", cancellationToken: Ct));
        await NoAccess(() => f.Rest.DeleteAllMessageReactionsAsync(f.General.Id, message, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Add)]
    public async Task AddReaction_RefusedPermission_DoesNotConsumeAnInterceptRule()
    {
        await using var f = Plain(Permissions.ViewChannel);
        var message = f.General.Message("hello", f.Discord.ApplicationId);
        using var rule = f.Discord.Rest.Intercept(Add, RestEffect.Error(HttpStatusCode.InternalServerError));

        await Missing(() => React(f, message, "👍"));
        f.Grant(Reader | Permissions.AddReactions);

        var injected = await Assert.ThrowsAsync<RestException>(() => React(f, message, "👍"));
        Assert.Equal(HttpStatusCode.InternalServerError, injected.StatusCode);
    }

    [Theory]
    [InlineData(Permissions.ViewChannel)] // the permission of the route
    [InlineData(Permissions.ViewChannel | Permissions.ReadMessageHistory)] // the one of a first reaction
    [Parity(Add)]
    public async Task AddReaction_PermissionRemovedDuringADelay_IsJudgedByTheOperation(Permissions after)
    {
        var clock = new FakeTimeProvider(RestTestHarness.Start);
        var armed = new TimerProbe(clock);
        await using var f = Plain(Reader | Permissions.AddReactions, new FakeDiscordOptions { TimeProvider = armed });
        var message = f.General.Message("hello", f.Discord.ApplicationId);
        using var rule = f.Discord.Rest.Intercept(Add, RestEffect.Delay(TimeSpan.FromSeconds(1)));

        var call = Missing(() => React(f, message, "👍"));
        await armed.Armed.WaitAsync(Guard, Ct);
        f.Grant(after);
        clock.Advance(TimeSpan.FromSeconds(1));

        await call.WaitAsync(Guard, Ct);
        Assert.Equal(0, ReactionCount(f, message));
    }
}
