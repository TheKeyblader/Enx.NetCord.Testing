using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The partial channel of a thread, invoked in or resolved: the fields of any channel plus <c>thread_metadata</c>
/// (<c>receiving-and-responding.mdx</c>, « Resolved Data Structure », note **), without which NetCord throws when it reads
/// <see cref="GuildThread.Metadata"/>.
/// </summary>
public sealed class ThreadChannelPayloadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static SeededThread Start(SeededTextChannel parent, ulong owner, bool isPrivate) =>
        isPrivate
            ? parent.PrivateThread("topic", owner, options: new() { AutoArchiveDuration = 60, Invitable = false })
            : parent.Thread("topic", owner, options: new() { AutoArchiveDuration = 60 });

    [Theory]
    [Parity("field:channel")]
    [Parity("field:resolved")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_InAThread_NetCordReadsItsMetadataAndItsParent(bool isPrivate)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var parent = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var thread = Start(parent, alice, isPrivate);

        var called = false;
        await discord
            .Interactions.SlashCommand("ping", alice, thread.Id)
            .WithChannel("where", thread.Id)
            .ExecuteAsync(
                interaction =>
                {
                    var resolved = Assert.IsType<SlashCommandInteraction>(interaction).Data.ResolvedData!.Channels![thread.Id];
                    foreach (var channel in new object[] { interaction.Channel, resolved })
                    {
                        var read = Assert.IsAssignableFrom<GuildThread>(channel);
                        Assert.Equal(isPrivate, read is PrivateGuildThread);
                        Assert.Equal(parent.Id, read.ParentId);
                        Assert.Null(read.Position);
                        Assert.False(read.Metadata.Archived);
                        Assert.False(read.Metadata.Locked);
                        Assert.Equal(60, (int)read.Metadata.AutoArchiveDuration);
                        Assert.Equal(isPrivate ? false : null, read.Metadata.Invitable);
                        Assert.NotEqual(default, read.Metadata.CreateTimestamp);
                    }

                    called = true;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        Assert.True(called);
    }

    [Theory]
    [Parity("field:channel")]
    [Parity("field:resolved")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Materialize_Thread_AddsOnlyThreadMetadataToTheDocumentedFields(bool isPrivate)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var parent = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var thread = Start(parent, alice, isPrivate);

        var (inThread, resolvedThread) = Channels(discord, alice, thread.Id, thread.Id);
        var (ordinary, resolvedOrdinary) = Channels(discord, alice, parent.Id, parent.Id);

        // Neither owner_id, message_count, member_count nor member; no position, nsfw nor topic, which a thread does not have.
        string[] expected =
        [
            "app_permissions",
            "flags",
            "guild_id",
            "id",
            "name",
            "parent_id",
            "permissions",
            "rate_limit_per_user",
            "thread_metadata",
            "type",
        ];
        foreach (var channel in new[] { inThread, resolvedThread })
        {
            Assert.Equal(expected, channel.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            Assert.Equal(isPrivate, channel.GetProperty("thread_metadata").TryGetProperty("invitable", out _));
        }

        foreach (var channel in new[] { ordinary, resolvedOrdinary })
        {
            Assert.False(channel.TryGetProperty("thread_metadata", out _));
            Assert.True(channel.TryGetProperty("position", out _));
        }
    }

    // The docs list the fields of a resolved channel (note **), without applied_tags; they do not list those of the invoked one (hypothesis).
    [Fact]
    [Parity("field:channel")]
    [Parity("field:resolved")]
    public async Task ExecuteAsync_InAPost_OnlyTheInvokedChannelHasItsTags()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var forum = guild.ForumChannel("support");
        var bug = forum.Tag("bug");
        var tagged = forum.Post("a", "body", alice, options: new() { AppliedTagIds = [bug] });
        var plain = forum.Post("b", "body", alice);
        PublicGuildThread? invoked = null;
        PublicGuildThread? resolved = null;

        await discord
            .Interactions.SlashCommand("ping", alice, tagged.Id)
            .WithChannel("where", tagged.Id)
            .ExecuteAsync(
                interaction =>
                {
                    invoked = Assert.IsType<PublicGuildThread>(interaction.Channel);
                    var data = Assert.IsType<SlashCommandInteraction>(interaction).Data;
                    resolved = Assert.IsType<PublicGuildThread>(data.ResolvedData!.Channels![tagged.Id]);
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        Assert.Equal((forum.Id, "a"), (invoked!.ParentId, invoked.Name));
        Assert.Equal([bug], invoked.AppliedTags!);
        Assert.Null(resolved!.AppliedTags);
        Assert.Equal(0, Channels(discord, alice, plain.Id, plain.Id).Root.GetProperty("applied_tags").GetArrayLength());
    }

    // The type of a thread is its own, not the one of its parent, for the channel_types of an option as for those of a menu.
    [Theory]
    [Parity("option:7")]
    [Parity("interaction:3/channel_select")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChannelTypes_Thread_IsJudgedOnItsOwnType(bool menu)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var parent = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var thread = Start(parent, alice, isPrivate: false).Id;
        var secret = Start(parent, alice, isPrivate: true).Id;
        using var rest = discord.CreateRestClient();
        ChannelType[] types = [ChannelType.PublicGuildThread, ChannelType.AnnouncementGuildThread];
        ulong panel = 0;
        if (menu)
        {
            var message = new MessageProperties { Components = [new ChannelMenuProperties("where") { ChannelTypes = types }] };
            panel = (await rest.SendMessageAsync(thread, message, cancellationToken: Ct)).Id;
        }
        else
        {
            var command = new SlashCommandProperties("move", "Moves")
            {
                Options = [new(ApplicationCommandOptionType.Channel, "where", "Where") { ChannelTypes = types }],
            };
            await rest.CreateGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, command, cancellationToken: Ct);
        }

        InteractionRequest Choose(ulong channel) =>
            menu
                ? discord.Interactions.ChannelMenu("where", alice, panel, channel)
                : discord.Interactions.SlashCommand("move", alice, thread).WithChannel("where", channel);

        await Choose(thread).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);
        foreach (var refused in new[] { parent.Id, secret })
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Choose(refused).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
            );
            Assert.Contains("channel_types", exception.Message, StringComparison.Ordinal);
        }
    }

    private static (JsonElement Root, JsonElement Resolved) Channels(FakeDiscord discord, ulong user, ulong channel, ulong option)
    {
        var request = discord.Interactions.SlashCommand("ping", user, channel).WithChannel("where", option);
        var (_, payload) = discord.Interactions.Materialize(request, InteractionDelivery.Direct);
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement.Clone();
        return (
            root.GetProperty("channel"),
            root.GetProperty("data").GetProperty("resolved").GetProperty("channels").GetProperty(Id(option))
        );
    }
}
