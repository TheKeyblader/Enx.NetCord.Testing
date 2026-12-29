using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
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
