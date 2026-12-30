using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Emojis.EmojisTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>
/// An operation on an invite, a webhook, an emoji, a sticker or a thread reserves the ID of its entry before its first write (M4-REST-08E):
/// a generator that fails leaves nothing written, whichever ID it fails on.
/// </summary>
public sealed class ResourceAuditLogFailureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Ids(
        ulong Guild,
        ulong Channel,
        ulong Forum,
        ulong Webhook,
        string Invite,
        ulong Emoji,
        ulong Sticker,
        ulong Thread,
        ulong OlderMessage
    );

    // Each operation, with the number of IDs it takes.
    private static readonly Dictionary<string, (int Count, Func<RestClient, Ids, Task> Run)> Operations = new()
    {
        ["invite creation"] = (2, (rest, ids) =>
            rest.CreateGuildChannelInviteAsync(ids.Channel, new InviteProperties { MaxUses = 3 }, cancellationToken: Ct)
        ),
        ["invite deletion"] = (1, (rest, ids) => rest.DeleteInviteAsync(ids.Invite, cancellationToken: Ct)),
        ["webhook creation"] = (2, (rest, ids) => rest.CreateWebhookAsync(ids.Channel, new("new"), cancellationToken: Ct)),
        ["webhook update"] = (1, (rest, ids) => rest.ModifyWebhookAsync(ids.Webhook, o => o.Name = "renamed", cancellationToken: Ct)),
        ["webhook deletion"] = (1, (rest, ids) => rest.DeleteWebhookAsync(ids.Webhook, cancellationToken: Ct)),
        ["emoji creation"] = (2, (rest, ids) => rest.CreateGuildEmojiAsync(ids.Guild, new("new", PngImage), cancellationToken: Ct)),
        ["emoji update"] = (1, (rest, ids) =>
            rest.ModifyGuildEmojiAsync(ids.Guild, ids.Emoji, o => o.Name = "renamed", cancellationToken: Ct)
        ),
        ["emoji deletion"] = (1, (rest, ids) => rest.DeleteGuildEmojiAsync(ids.Guild, ids.Emoji, cancellationToken: Ct)),
        ["sticker creation"] = (2, (rest, ids) =>
            rest.CreateGuildStickerAsync(
                ids.Guild,
                new(new AttachmentProperties("new", new MemoryStream(Png)), StickerFormat.Png, ["hello"]),
                cancellationToken: Ct
            )
        ),
        ["sticker update"] = (1, (rest, ids) =>
            rest.ModifyGuildStickerAsync(ids.Guild, ids.Sticker, o => o.Name = "renamed", cancellationToken: Ct)
        ),
        ["sticker deletion"] = (1, (rest, ids) => rest.DeleteGuildStickerAsync(ids.Guild, ids.Sticker, cancellationToken: Ct)),
        ["thread creation"] = (2, (rest, ids) =>
            rest.CreateGuildThreadAsync(
                ids.Channel,
                new GuildThreadProperties("new") { ChannelType = ChannelType.PublicGuildThread },
                cancellationToken: Ct
            )
        ),
        // The message is no longer the last one of the channel: the system message of the thread takes an ID, then the entry.
        ["thread creation from an older message"] = (2, (rest, ids) =>
            rest.CreateGuildThreadAsync(ids.Channel, ids.OlderMessage, new GuildThreadFromMessageProperties("new"), cancellationToken: Ct)
        ),
        // The system message of the rename takes an ID, then the entry.
        ["thread rename"] = (2, (rest, ids) => rest.ModifyGuildChannelAsync(ids.Thread, o => o.Name = "renamed", cancellationToken: Ct)),
        ["forum post creation"] = (2, (rest, ids) =>
            rest.CreateForumGuildThreadAsync(ids.Forum, new("new", new() { Content = "hello" }), cancellationToken: Ct)
        ),
        ["thread update"] = (1, (rest, ids) => rest.ModifyGuildChannelAsync(ids.Thread, o => o.Locked = true, cancellationToken: Ct)),
        ["thread deletion"] = (1, (rest, ids) => rest.DeleteChannelAsync(ids.Thread, cancellationToken: Ct)),
    };

    public static TheoryData<string, int> Failures
    {
        get
        {
            var data = new TheoryData<string, int>();
            foreach (var (name, operation) in Operations)
            {
                for (var allowed = 0; allowed < operation.Count; allowed++)
                {
                    data.Add(name, allowed);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Operation_IdGeneratorFails_WritesNothing(string name, int allowedIds)
    {
        var snowflakes = new DefaultSnowflakeGenerator();
        var allowed = int.MaxValue;
        var generator = new ScriptedGenerator(at =>
            allowed-- > 0 ? snowflakes.Next(at) : throw new InvalidOperationException("No more IDs.")
        );
        await using var discord = FakeDiscord.Create(new() { SnowflakeGenerator = generator });
        using var rest = discord.CreateRestClient();
        var ids = await SeedAsync(discord, rest);
        var before = await ReadResourcesAsync(rest, ids);
        var entries = (await ReadLogAsync(rest, ids.Guild)).Length;
        using var subscription = discord.State.SubscribeGateway();

        allowed = allowedIds;
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Operations[name].Run(rest, ids));

        Assert.Equal("No more IDs.", exception.Message);
        Assert.Empty(Drain(subscription));
        allowed = int.MaxValue;
        Assert.Equal(before, await ReadResourcesAsync(rest, ids));
        Assert.Equal(entries, (await ReadLogAsync(rest, ids.Guild)).Length);
    }

    public static TheoryData<string> Names => new(Operations.Keys);

    // The count of the table is exact: with that many IDs the operation goes through, and the failures above cover each one.
    [Theory]
    [MemberData(nameof(Names))]
    public async Task Operation_IdGeneratorGivesEveryIdItTakes_WritesItsEntry(string name)
    {
        var snowflakes = new DefaultSnowflakeGenerator();
        var allowed = int.MaxValue;
        var generator = new ScriptedGenerator(at =>
            allowed-- > 0 ? snowflakes.Next(at) : throw new InvalidOperationException("No more IDs.")
        );
        await using var discord = FakeDiscord.Create(new() { SnowflakeGenerator = generator });
        using var rest = discord.CreateRestClient();
        var ids = await SeedAsync(discord, rest);
        var entries = (await ReadLogAsync(rest, ids.Guild)).Length;

        allowed = Operations[name].Count;
        await Operations[name].Run(rest, ids);

        allowed = int.MaxValue;
        Assert.Equal(entries + 1, (await ReadLogAsync(rest, ids.Guild)).Length);
    }

    private static async Task<Ids> SeedAsync(FakeDiscord discord, RestClient rest)
    {
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var channel = guild.TextChannel("general");
        var forum = guild.ForumChannel("help");
        var webhook = await rest.CreateWebhookAsync(channel.Id, new("hook"), cancellationToken: Ct);
        var older = channel.Message("first", alice);
        channel.Message("last", alice);
        return new(
            guild.Id,
            channel.Id,
            forum.Id,
            webhook.Id,
            channel.Invite(alice),
            guild.Emoji("wave"),
            guild.Sticker("hello"),
            channel.Thread("topic", alice).Id,
            older
        );
    }

    private static async Task<string> ReadResourcesAsync(RestClient rest, Ids ids)
    {
        var resources = new System.Text.StringBuilder();
        foreach (
            var route in new[]
            {
                $"/guilds/{ids.Guild}",
                $"/guilds/{ids.Guild}/channels",
                $"/guilds/{ids.Guild}/threads/active",
                $"/guilds/{ids.Guild}/webhooks",
                $"/guilds/{ids.Guild}/stickers",
                $"/channels/{ids.Channel}/invites",
                $"/channels/{ids.Channel}/messages",
            }
        )
        {
            await using var content = await rest.SendRequestAsync(HttpMethod.Get, $"{route}", cancellationToken: Ct);
            using var reader = new StreamReader(content);
            resources.AppendLine(await reader.ReadToEndAsync(Ct));
        }

        return resources.ToString();
    }
}
