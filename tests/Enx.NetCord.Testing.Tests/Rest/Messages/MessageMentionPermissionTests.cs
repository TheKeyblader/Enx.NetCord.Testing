using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// The mentions the bot may not make (ADR 0019, § 2): without <c>MENTION_EVERYONE</c>, <c>@everyone</c>, <c>@here</c> and the roles that are
/// not mentionable mention nobody, and the message is written all the same. Through the real NetCord <see cref="RestClient"/>.
/// </summary>
public sealed class MessageMentionPermissionTests
{
    private const Permissions Writer = Permissions.ViewChannel | Permissions.SendMessages | Permissions.ReadMessageHistory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Roles(ulong Locked, ulong Open)
    {
        public string Content => $"@everyone @here <@&{Locked}> <@&{Open}>";
    }

    private static Roles SeedRoles(Fixture f) => new(f.Guild.Role("Locked"), f.Guild.Role("Open", options: new() { Mentionable = true }));

    private static void AssertMentions(RestMessage message, bool everyone, params ulong[] roles)
    {
        Assert.Equal(everyone, message.MentionEveryone);
        Assert.Equal(roles, message.MentionedRoleIds);
    }

    [Theory]
    [Parity("POST /channels/{channel_id}/messages")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendMessage_Mentions_FollowMentionEveryoneAndTheMentionableFlag(bool allowed)
    {
        await using var f = Plain(Writer | (allowed ? Permissions.MentionEveryone : 0));
        var roles = SeedRoles(f);
        ulong[] mentioned = allowed ? [roles.Locked, roles.Open] : [roles.Open];

        var sent = await f.Rest.SendMessageAsync(f.General.Id, new() { Content = roles.Content }, cancellationToken: Ct);
        var read = await f.Rest.GetMessageAsync(f.General.Id, sent.Id, cancellationToken: Ct);

        Assert.Equal(roles.Content, sent.Content);
        AssertMentions(sent, allowed, mentioned);
        AssertMentions(read, allowed, mentioned);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessage_AllowedMentionsNamingThem_DoNotReplaceThePermission()
    {
        await using var f = Plain(Writer);
        var roles = SeedRoles(f);

        var sent = await f.Rest.SendMessageAsync(
            f.General.Id,
            new()
            {
                Content = roles.Content,
                AllowedMentions = new AllowedMentionsProperties { Everyone = true, AllowedRoles = [roles.Locked, roles.Open] },
            },
            cancellationToken: Ct
        );

        AssertMentions(sent, everyone: false, roles.Open);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessage_MentionEveryoneFromAnOverwrite_Counts()
    {
        await using var f = Plain(Writer);
        var roles = SeedRoles(f);
        f.General.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.MentionEveryone);

        var sent = await f.Rest.SendMessageAsync(f.General.Id, new() { Content = roles.Content }, cancellationToken: Ct);

        AssertMentions(sent, everyone: true, roles.Locked, roles.Open);
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModifyMessage_Mentions_AreJudgedOnThePermissionsOfTheMoment(bool allowedAtTheEdit)
    {
        await using var f = Plain(Writer | (allowedAtTheEdit ? 0 : Permissions.MentionEveryone));
        var roles = SeedRoles(f);
        var sent = await f.Rest.SendMessageAsync(f.General.Id, new() { Content = roles.Content }, cancellationToken: Ct);
        f.Grant(Writer | (allowedAtTheEdit ? Permissions.MentionEveryone : 0));
        ulong[] mentioned = allowedAtTheEdit ? [roles.Locked, roles.Open] : [roles.Open];

        var edited = await f.Rest.ModifyMessageAsync(
            f.General.Id,
            sent.Id,
            o => o.Content = roles.Content + " again",
            cancellationToken: Ct
        );
        var read = await f.Rest.GetMessageAsync(f.General.Id, sent.Id, cancellationToken: Ct);

        AssertMentions(edited, allowedAtTheEdit, mentioned);
        AssertMentions(read, allowedAtTheEdit, mentioned);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task ModifyMessage_TheResponseOfAnInteraction_IsJudgedAsAnyEditOfTheBot()
    {
        await using var f = Plain(Writer | Permissions.UseApplicationCommands);
        var roles = SeedRoles(f);
        var alice = f.Guild.Member("alice");
        RestMessage? response = null;
        await f
            .Discord.Interactions.SlashCommand("ping", alice, f.General.Id)
            .ExecuteAsync(
                async interaction =>
                {
                    await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                    response = await interaction.GetResponseAsync(cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        var edited = await f.Rest.ModifyMessageAsync(
            f.General.Id,
            response!.Id,
            o =>
            {
                o.Content = roles.Content;
                o.AllowedMentions = new AllowedMentionsProperties { Everyone = true, AllowedRoles = [roles.Locked, roles.Open] };
            },
            cancellationToken: Ct
        );

        AssertMentions(edited, everyone: false, roles.Open);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessage_AdministratorBotAndSeed_MentionEveryRole()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var locked = guild.Role("Locked");
        var content = $"@everyone <@&{locked}>";
        var seeded = general.Message(content, guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(general.Id, new() { Content = content }, cancellationToken: Ct);

        AssertMentions(sent, everyone: true, locked);
        AssertMentions(await rest.GetMessageAsync(general.Id, seeded, cancellationToken: Ct), everyone: true, locked);
    }
}
