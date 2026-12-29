using System.Globalization;
using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// The <c>permission_overwrites</c> of every type of guild channel (M4-T-01), written and read through the real NetCord
/// <see cref="RestClient"/>: <c>type</c> is a number, <c>allow</c> and <c>deny</c> are strings holding 64-bit sets, on every route that
/// returns a channel. Every response is checked against the OpenAPI contract in strict mode. Threads are out of scope (M4-T-02).
/// </summary>
[Trait("Category", "Conformance")]
public sealed class PermissionOverwritesConformanceTests
{
    private const string GetChannel = "GET /channels/{channel_id}";
    private const string PatchChannel = "PATCH /channels/{channel_id}";
    private const string ListChannels = "GET /guilds/{guild_id}/channels";
    private const string CreateChannel = "POST /guilds/{guild_id}/channels";
    private const string MoveChannels = "PATCH /guilds/{guild_id}/channels";
    private const string PutOverwrite = "PUT /channels/{channel_id}/permissions/{overwrite_id}";
    private const string DeleteOverwrite = "DELETE /channels/{channel_id}/permissions/{overwrite_id}";

    // Sets holding defined permissions above bit 31, sent by the bot.
    private const Permissions RoleAllow = Permissions.RequestToSpeak | Permissions.BypassSlowmode;
    private const Permissions RoleDeny = Permissions.PinMessages | Permissions.SendMessages;
    private const Permissions MemberAllow = Permissions.PinMessages | Permissions.ViewChannel;
    private const Permissions MemberDeny = Permissions.RequestToSpeak | Permissions.BypassSlowmode;

    // Bits no permission defines yet, above what a double holds exactly: written by the seed only, to prove nothing rounds them.
    private const Permissions WideAllow = (Permissions)((1UL << 62) | (1UL << 53) | 1UL);
    private const Permissions WideDeny = (Permissions)((1UL << 63) | (1UL << 32) | (1UL << 1));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Overwrite(ulong Id, PermissionOverwriteType Type, Permissions Allow, Permissions Deny)
    {
        public PermissionOverwriteProperties ToProperties() => new(Id, Type) { Allowed = Allow, Denied = Deny };
    }

    private sealed record SeededChannel(ulong Id, Type NetCordType, Action<ulong, Permissions, Permissions> SetOverwrite);

    private static SeededChannel[] SeedEveryType(SeededGuild guild)
    {
        var text = guild.TextChannel("text");
        var news = guild.AnnouncementChannel("news");
        var voice = guild.VoiceChannel("voice");
        var stage = guild.StageChannel("stage");
        var category = guild.Category("category");
        var forum = guild.ForumChannel("forum");
        var media = guild.MediaChannel("media");
        return
        [
            new(text.Id, typeof(TextGuildChannel), text.SetPermissionOverwrite),
            new(news.Id, typeof(AnnouncementGuildChannel), news.SetPermissionOverwrite),
            new(voice.Id, typeof(VoiceGuildChannel), voice.SetPermissionOverwrite),
            new(stage.Id, typeof(StageGuildChannel), stage.SetPermissionOverwrite),
            new(category.Id, typeof(CategoryGuildChannel), category.SetPermissionOverwrite),
            new(forum.Id, typeof(ForumGuildChannel), forum.SetPermissionOverwrite),
            new(media.Id, typeof(MediaForumGuildChannel), media.SetPermissionOverwrite),
        ];
    }

    private static void AssertOverwrites(INamedChannel channel, params Overwrite[] expected)
    {
        var overwrites = Assert.IsAssignableFrom<IGuildChannel>(channel).PermissionOverwrites;
        Assert.Equal(
            expected.OrderBy(o => o.Id),
            overwrites.Values.Select(o => new Overwrite(o.Id, o.Type, o.Allowed, o.Denied)).OrderBy(o => o.Id)
        );
        Assert.All(expected, o => Assert.Equal(o.Id, overwrites[o.Id].Id));
    }

    // GetString and GetInt32 throw on the other JSON kind: ids, allow and deny are strings, type is a number.
    private static void AssertWireOverwrites(JsonElement channel, params Overwrite[] expected) =>
        Assert.Equal(
            expected
                .OrderBy(o => o.Id)
                .Select(o =>
                    (
                        o.Id.ToString(CultureInfo.InvariantCulture),
                        (int)o.Type,
                        ((ulong)o.Allow).ToString(CultureInfo.InvariantCulture),
                        ((ulong)o.Deny).ToString(CultureInfo.InvariantCulture)
                    )
                ),
            channel
                .GetProperty("permission_overwrites")
                .EnumerateArray()
                .Select(o =>
                    (
                        o.GetProperty("id").GetString()!,
                        o.GetProperty("type").GetInt32(),
                        o.GetProperty("allow").GetString()!,
                        o.GetProperty("deny").GetString()!
                    )
                )
                .OrderBy(o => ulong.Parse(o.Item1, CultureInfo.InvariantCulture))
        );

    private static JsonElement LastBody(FakeDiscord discord) => discord.Recorded.Requests[^1].ResponseBody!.Value;

    private static JsonElement ChannelIn(JsonElement list, ulong id) =>
        list.EnumerateArray().Single(c => c.GetProperty("id").GetString() == id.ToString(CultureInfo.InvariantCulture));

    [Fact]
    [Parity(GetChannel)]
    public async Task GetChannelAsync_EachChannelTypeWithRoleAndMemberOverwrites_ReturnsThemAndConforms()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = new Overwrite(guild.Role("role"), PermissionOverwriteType.Role, RoleAllow, RoleDeny);
        var member = new Overwrite(guild.Member("alice"), PermissionOverwriteType.User, WideAllow, WideDeny);
        var channels = SeedEveryType(guild);
        using var rest = discord.CreateRestClient();

        foreach (var seeded in channels)
        {
            seeded.SetOverwrite(role.Id, role.Allow, role.Deny);
            seeded.SetOverwrite(member.Id, member.Allow, member.Deny);

            var channel = Assert.IsAssignableFrom<INamedChannel>(await rest.GetChannelAsync(seeded.Id, cancellationToken: Ct));

            Assert.Equal(seeded.NetCordType, channel.GetType());
            AssertOverwrites(channel, role, member);
            AssertWireOverwrites(LastBody(discord), role, member);
        }

        ContractAssert.Conforms(discord, GetChannel);
    }

    [Fact]
    [Parity(ListChannels)]
    public async Task GetGuildChannelsAsync_EachChannelTypeWithRoleAndMemberOverwrites_ReturnsThemAndConforms()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = new Overwrite(guild.Role("role"), PermissionOverwriteType.Role, RoleAllow, RoleDeny);
        var member = new Overwrite(guild.Member("alice"), PermissionOverwriteType.User, WideAllow, WideDeny);
        var seeded = SeedEveryType(guild);
        foreach (var channel in seeded)
        {
            channel.SetOverwrite(role.Id, role.Allow, role.Deny);
            channel.SetOverwrite(member.Id, member.Allow, member.Deny);
        }

        var bare = guild.TextChannel("bare");
        using var rest = discord.CreateRestClient();

        var channels = await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct);

        Assert.Equal(seeded.Length + 1, channels.Count);
        var body = LastBody(discord);
        foreach (var expected in seeded)
        {
            var channel = channels.Single(c => c.Id == expected.Id);
            Assert.Equal(expected.NetCordType, channel.GetType());
            AssertOverwrites((INamedChannel)channel, role, member);
            AssertWireOverwrites(ChannelIn(body, expected.Id), role, member);
        }

        AssertOverwrites((INamedChannel)channels.Single(c => c.Id == bare.Id));
        AssertWireOverwrites(ChannelIn(body, bare.Id));
        ContractAssert.Conforms(discord, ListChannels);
    }

    // No media channel here: the bot cannot create one (ADR 0018).
    [Fact]
    [Parity(CreateChannel)]
    public async Task CreateGuildChannelAsync_EachCreatableTypeWithOverwrites_ReturnsThemAndConforms()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.Community, GuildFeatures.News]);
        var role = new Overwrite(guild.Role("role"), PermissionOverwriteType.Role, RoleAllow, RoleDeny);
        var member = new Overwrite(guild.Member("alice"), PermissionOverwriteType.User, MemberAllow, MemberDeny);
        using var rest = discord.CreateRestClient();

        foreach (
            var type in new[]
            {
                ChannelType.TextGuildChannel,
                ChannelType.AnnouncementGuildChannel,
                ChannelType.VoiceGuildChannel,
                ChannelType.StageGuildChannel,
                ChannelType.CategoryChannel,
                ChannelType.ForumGuildChannel,
            }
        )
        {
            var created = await rest.CreateGuildChannelAsync(
                guild.Id,
                new GuildChannelProperties("new", type) { PermissionOverwrites = [role.ToProperties(), member.ToProperties()] },
                cancellationToken: Ct
            );

            AssertOverwrites((INamedChannel)created, role, member);
            AssertWireOverwrites(LastBody(discord), role, member);
        }

        ContractAssert.Conforms(discord, CreateChannel);
    }

    [Fact]
    [Parity(CreateChannel)]
    [Parity(GetChannel)]
    public async Task CreateGuildChannelAsync_InACategoryWithoutAList_ReturnsTheCopiedOverwritesAndConforms()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.Community, GuildFeatures.News]);
        var role = new Overwrite(guild.Role("role"), PermissionOverwriteType.Role, RoleAllow, RoleDeny);
        var member = new Overwrite(guild.Member("alice"), PermissionOverwriteType.User, WideAllow, WideDeny);
        var category = guild.Category("category");
        category.SetPermissionOverwrite(role.Id, role.Allow, role.Deny);
        category.SetPermissionOverwrite(member.Id, member.Allow, member.Deny);
        var media = category.MediaChannel("media"); // the bot cannot create one (ADR 0018): the seed copies the list too
        using var rest = discord.CreateRestClient();

        foreach (
            var type in new[]
            {
                ChannelType.TextGuildChannel,
                ChannelType.AnnouncementGuildChannel,
                ChannelType.VoiceGuildChannel,
                ChannelType.StageGuildChannel,
                ChannelType.ForumGuildChannel,
            }
        )
        {
            var created = await rest.CreateGuildChannelAsync(
                guild.Id,
                new GuildChannelProperties("new", type) { ParentId = category.Id },
                cancellationToken: Ct
            );

            AssertOverwrites((INamedChannel)created, role, member);
            AssertWireOverwrites(LastBody(discord), role, member);
        }

        AssertOverwrites((INamedChannel)await rest.GetChannelAsync(media.Id, cancellationToken: Ct), role, member);
        AssertWireOverwrites(LastBody(discord), role, member);
        ContractAssert.Conforms(discord, CreateChannel, GetChannel);
    }

    [Fact]
    [Parity(MoveChannels)]
    [Parity(GetChannel)]
    public async Task ModifyGuildChannelPositionsAsync_LockPermissions_GivesTheChannelTheCategoryOverwrites()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = new Overwrite(guild.Role("role"), PermissionOverwriteType.Role, RoleAllow, RoleDeny);
        var category = guild.Category("category");
        category.SetPermissionOverwrite(role.Id, role.Allow, role.Deny);
        var media = guild.MediaChannel("media");
        media.SetPermissionOverwrite(guild.Member("alice"), deny: Permissions.SendMessages);
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelPositionsAsync(
            guild.Id,
            [new GuildChannelPositionProperties(media.Id) { ParentId = category.Id, LockPermissions = true }],
            cancellationToken: Ct
        );
        var moved = await rest.GetChannelAsync(media.Id, cancellationToken: Ct);

        AssertOverwrites((INamedChannel)moved, role);
        AssertWireOverwrites(LastBody(discord), role);
        ContractAssert.Conforms(discord, MoveChannels, GetChannel);
    }

    [Fact]
    [Parity(PatchChannel)]
    public async Task ModifyGuildChannelAsync_OverwritesOfEachChannelType_ReturnsThemAndConforms()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = new Overwrite(guild.Role("role"), PermissionOverwriteType.Role, RoleAllow, RoleDeny);
        var member = new Overwrite(guild.Member("alice"), PermissionOverwriteType.User, MemberAllow, MemberDeny);
        var channels = SeedEveryType(guild);
        using var rest = discord.CreateRestClient();

        foreach (var seeded in channels)
        {
            var modified = await rest.ModifyGuildChannelAsync(
                seeded.Id,
                o => o.PermissionOverwrites = [role.ToProperties(), member.ToProperties()],
                cancellationToken: Ct
            );

            Assert.Equal(seeded.NetCordType, modified.GetType());
            AssertOverwrites((INamedChannel)modified, role, member);
            AssertWireOverwrites(LastBody(discord), role, member);
        }

        ContractAssert.Conforms(discord, PatchChannel);
    }

    [Fact]
    [Parity(PutOverwrite)]
    [Parity(DeleteOverwrite)]
    [Parity(GetChannel)]
    public async Task ModifyAndDeleteGuildChannelPermissionAsync_EachChannelType_Returns204AndTheChannelConforms()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = new Overwrite(guild.Role("role"), PermissionOverwriteType.Role, default, RoleDeny);
        var member = new Overwrite(guild.Member("alice"), PermissionOverwriteType.User, MemberAllow, MemberDeny);
        var everyone = new Overwrite(guild.Id, PermissionOverwriteType.Role, Permissions.PinMessages, Permissions.BypassSlowmode);
        var channels = SeedEveryType(guild);
        using var rest = discord.CreateRestClient();

        foreach (var seeded in channels)
        {
            await rest.ModifyGuildChannelPermissionsAsync(seeded.Id, role.ToProperties(), cancellationToken: Ct);
            await rest.ModifyGuildChannelPermissionsAsync(seeded.Id, member.ToProperties(), cancellationToken: Ct);
            await rest.ModifyGuildChannelPermissionsAsync(seeded.Id, everyone.ToProperties(), cancellationToken: Ct);

            AssertOverwrites((INamedChannel)await rest.GetChannelAsync(seeded.Id, cancellationToken: Ct), role, member, everyone);
            AssertWireOverwrites(LastBody(discord), role, member, everyone);

            await rest.DeleteGuildChannelPermissionAsync(seeded.Id, member.Id, cancellationToken: Ct);

            AssertOverwrites((INamedChannel)await rest.GetChannelAsync(seeded.Id, cancellationToken: Ct), role, everyone);
            AssertWireOverwrites(LastBody(discord), role, everyone);
        }

        Assert.All(discord.Recorded.Requests.Where(r => r.Method is "PUT" or "DELETE"), r =>
            Assert.Equal(HttpStatusCode.NoContent, r.StatusCode)
        );
        ContractAssert.Conforms(discord, PutOverwrite, DeleteOverwrite, GetChannel);
    }

    [Theory]
    [InlineData(PermissionOverwriteType.Role, 10011)]
    [InlineData(PermissionOverwriteType.User, 10013)]
    [Parity(PutOverwrite)]
    [Parity("10011")]
    [Parity("10013")]
    public async Task ModifyGuildChannelPermissionsAsync_UnknownTarget_ReturnsTheDiscordErrorEnvelope(
        PermissionOverwriteType type,
        int code
    )
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelPermissionsAsync(general.Id, new PermissionOverwriteProperties(123456789, type), cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.NotFound, code), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, PutOverwrite);
    }
}
