using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>The entries of the guild channels, actions 10 to 12 (M4-REST-08D, ADR 0023), read through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class ChannelAuditLogTests
{
    private const string Route = "GET /guilds/{guild_id}/audit-logs";
    private const string Create = "POST /guilds/{guild_id}/channels";
    private const string Patch = "PATCH /channels/{channel_id}";
    private const string Delete = "DELETE /channels/{channel_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Route)]
    [Parity(Create)]
    public async Task CreateGuildChannelAsync_TextChannel_WritesEveryStoredFieldAsANewValue()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("lobby");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildChannelAsync(
            guild.Id,
            new("news", ChannelType.TextGuildChannel) { ParentId = lobby.Id, Topic = "Daily" },
            Reason("setup"),
            Ct
        );

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal(
            (AuditLogEvent.ChannelCreate, discord.ApplicationId, created.Id, "setup"),
            (entry.ActionType, entry.UserId!.Value, entry.TargetId!.Value, entry.Reason!)
        );
        Assert.Null(entry.Options);
        Assert.Equal(
            [
                "type: none -> 0",
                "flags: none -> 0",
                "name: none -> \"news\"",
                $"parent_id: none -> \"{lobby.Id}\"",
                "rate_limit_per_user: none -> 0",
                "topic: none -> \"Daily\"",
                "nsfw: none -> false",
                "permission_overwrites: none -> []",
            ],
            ChangesOf(entry)
        );
    }

    [Fact]
    [Parity(Route)]
    [Parity(Create)]
    public async Task CreateGuildChannelAsync_OtherFamilies_WriteTheFieldsOfTheirFamily()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        await rest.CreateGuildChannelAsync(guild.Id, new("talk", ChannelType.VoiceGuildChannel), cancellationToken: Ct);
        await rest.CreateGuildChannelAsync(guild.Id, new("group", ChannelType.CategoryChannel), cancellationToken: Ct);
        await rest.CreateGuildChannelAsync(
            guild.Id,
            new("help", ChannelType.ForumGuildChannel)
            {
                AvailableTags = [new("bug") { Moderated = true }],
                DefaultReactionEmoji = EmojiProperties.Standard("👍"),
            },
            cancellationToken: Ct
        );

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(
            ["type", "flags", "name", "rate_limit_per_user", "bitrate", "user_limit", "nsfw", "permission_overwrites"],
            entries[0].Changes.Keys
        );
        Assert.Equal(["type", "flags", "name", "permission_overwrites"], entries[1].Changes.Keys);
        Assert.Equal(
            [
                "type",
                "flags",
                "name",
                "rate_limit_per_user",
                "nsfw",
                "default_thread_rate_limit_per_user",
                "available_tags",
                "default_reaction_emoji",
                "default_forum_layout",
                "permission_overwrites",
            ],
            entries[2].Changes.Keys
        );
        var forum = (await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct)).OfType<ForumGuildChannel>().Single();
        var tagId = forum.AvailableTags[0].Id;
        var changes = ChangesOf(entries[2]);
        Assert.Contains(
            $"available_tags: none -> [{{\"id\":\"{tagId}\",\"name\":\"bug\",\"moderated\":true,\"emoji_id\":null,\"emoji_name\":null}}]",
            changes
        );
        Assert.Contains("default_reaction_emoji: none -> {\"emoji_id\":null,\"emoji_name\":\"\\uD83D\\uDC4D\"}", changes);
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildChannelAsync_ChangedFields_WritesOnlyThose()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general", options: new() { Topic = "Old" });
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelAsync(
            general.Id,
            o =>
            {
                o.Name = "main";
                o.Topic = "New";
                o.Nsfw = true;
            },
            Reason("tidy"),
            Ct
        );
        await rest.ModifyGuildChannelAsync(general.Id, o => o.Slowmode = 5, cancellationToken: Ct);

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.All(entries, entry =>
        {
            Assert.Equal(AuditLogEvent.ChannelUpdate, entry.ActionType);
            Assert.Equal(general.Id, entry.TargetId!.Value);
            Assert.Null(entry.Options);
        });
        Assert.Equal(["tidy", null], entries.Select(entry => entry.Reason));
        Assert.Equal(["name: \"general\" -> \"main\"", "topic: \"Old\" -> \"New\"", "nsfw: false -> true"], ChangesOf(entries[0]));
        Assert.Equal(["rate_limit_per_user: 0 -> 5"], ChangesOf(entries[1]));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildChannelAsync_SameValuesOrThePositionAlone_WritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelAsync(general.Id, o => o.Name = "general", cancellationToken: Ct);
        // The position is counted by the position actions, not compared (ADR 0023, "position").
        await rest.ModifyGuildChannelAsync(general.Id, o => o.Position = 9, cancellationToken: Ct);

        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGroupDMChannelAsync_Renamed_WritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "Raid");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = "Raid night", cancellationToken: Ct);

        var facts = Drain(subscription);
        Assert.Contains(facts, fact => fact is ChannelUpdated);
        Assert.DoesNotContain(facts, fact => fact is AuditLogEntryCreated);
        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Delete)]
    public async Task DeleteChannelAsync_ChannelWithContent_WritesOneEntryWithTheOldValuesAndNothingForWhatItTakes()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var doomed = guild.TextChannel("doomed");
        doomed.Message("hello", alice);
        doomed.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages);
        using var rest = discord.CreateRestClient();
        await rest.CreateWebhookAsync(doomed.Id, new("hook"), cancellationToken: Ct);
        await rest.CreateGuildChannelInviteAsync(doomed.Id, cancellationToken: Ct);

        await rest.DeleteChannelAsync(doomed.Id, Reason("cleanup"), Ct);

        // The webhook and the invite have the entry of their creation only: leaving with their channel writes nothing.
        var log = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(
            [AuditLogEvent.WebhookCreate, AuditLogEvent.InviteCreate, AuditLogEvent.ChannelDelete],
            log.Select(written => written.ActionType)
        );
        var entry = log[^1];
        Assert.Equal((discord.ApplicationId, doomed.Id, "cleanup"), (entry.UserId!.Value, entry.TargetId!.Value, entry.Reason!));
        var overwrite = $"{{\"id\":\"{guild.Id}\",\"type\":0,\"allow\":\"0\",\"deny\":\"{(ulong)Permissions.SendMessages}\"}}";
        Assert.Equal(
            [
                "type: 0 -> none",
                "flags: 0 -> none",
                "name: \"doomed\" -> none",
                "rate_limit_per_user: 0 -> none",
                "nsfw: false -> none",
                $"permission_overwrites: [{overwrite}] -> none",
            ],
            ChangesOf(entry)
        );
    }

    [Fact]
    [Parity(Route)]
    [Parity(Delete)]
    public async Task DeleteChannelAsync_Category_WritesNothingForTheChildrenThatLeaveIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("lobby");
        lobby.TextChannel("general");
        using var rest = discord.CreateRestClient();

        await rest.DeleteChannelAsync(lobby.Id, cancellationToken: Ct);

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal((AuditLogEvent.ChannelDelete, lobby.Id), (entry.ActionType, entry.TargetId!.Value));
    }

    [Fact]
    [Parity(Route)]
    public async Task SeedBuildersAndGestures_WriteNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("lobby");
        var general = lobby.TextChannel("general");
        guild.ForumChannel("help");
        var role = guild.Role("VIPs");
        guild.SetRolePermissions(role, Permissions.SendMessages);
        general.SetPermissionOverwrite(role, allow: Permissions.AddReactions);
        general.SetPermissionOverwrite(role, allow: Permissions.Speak);
        general.RemovePermissionOverwrite(role);
        using var rest = discord.CreateRestClient();

        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }
}
