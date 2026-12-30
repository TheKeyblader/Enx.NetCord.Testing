using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>
/// The merge of the actions with a count (M4-REST-08B, ADR 0023, § 3): same author, target and channel, less than five minutes after the
/// creation of the entry (the duration and the key are hypotheses, UR-244).
/// </summary>
public sealed class AuditLogMergeTests
{
    private const string Route = "GET /guilds/{guild_id}/audit-logs";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Route)]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    public async Task DeleteMessageAsync_WithinFiveMinutesOfTheEntry_AddsToItsCountWithoutAFact()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new() { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var messages = Enumerable.Range(0, 4).Select(i => general.Message($"m{i}", alice)).ToArray();
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.DeleteMessageAsync(general.Id, messages[0], Reason("first"), Ct);
        clock.Advance(TimeSpan.FromMinutes(3));
        await rest.DeleteMessageAsync(general.Id, messages[1], Reason("second"), Ct);
        clock.Advance(TimeSpan.FromMinutes(2) - TimeSpan.FromTicks(1));
        await rest.DeleteMessageAsync(general.Id, messages[2], cancellationToken: Ct);
        clock.Advance(TimeSpan.FromTicks(1)); // five minutes after the creation, two after the last merge
        await rest.DeleteMessageAsync(general.Id, messages[3], Reason("late"), Ct);

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal([(3, "first"), (1, "late")], entries.Select(entry => (entry.Options!.Count!.Value, entry.Reason!)));
        var created = Drain(subscription).OfType<AuditLogEntryCreated>().ToArray();
        Assert.Equal(entries.Select(entry => entry.Id), created.Select(fact => fact.Entry.Id));
        Assert.Equal(1, created[0].Entry.Options!.Count); // the fact of the creation keeps its value
    }

    [Fact]
    [Parity(Route)]
    public async Task SeedDeleteMessage_AnotherAuthorChannelOrModerator_WritesItsOwnEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = guild.TextChannel("other");
        var mod = guild.Member("mod");
        var deputy = guild.Member("deputy");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();

        general.DeleteMessage(general.Message("1", alice), mod);
        general.DeleteMessage(general.Message("2", bob), mod);
        other.DeleteMessage(other.Message("3", alice), mod);
        general.DeleteMessage(general.Message("4", alice), deputy);
        general.DeleteMessage(general.Message("5", alice), mod); // the key of the first entry

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(
            [(mod, alice, general.Id, 2), (mod, bob, general.Id, 1), (mod, alice, other.Id, 1), (deputy, alice, general.Id, 1)],
            entries.Select(e => (e.UserId!.Value, e.TargetId!.Value, e.Options!.ChannelId!.Value, e.Options.Count!.Value))
        );
    }

    [Fact]
    [Parity(Route)]
    [Parity("POST /channels/{channel_id}/messages/bulk-delete")]
    public async Task DeleteMessagesAsync_Twice_AddsTheNumberOfMessagesToTheEntryOfTheChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = guild.TextChannel("other");
        var alice = guild.Member("alice");
        ulong[] Seeded(SeededTextChannel channel, int count) =>
            [.. Enumerable.Range(0, count).Select(i => channel.Message($"m{i}", alice))];
        using var rest = discord.CreateRestClient();

        await rest.DeleteMessagesAsync(general.Id, Seeded(general, 2), cancellationToken: Ct);
        await rest.DeleteMessagesAsync(other.Id, Seeded(other, 2), cancellationToken: Ct);
        await rest.DeleteMessagesAsync(general.Id, Seeded(general, 3), cancellationToken: Ct);

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal([(general.Id, 5), (other.Id, 2)], entries.Select(e => (e.TargetId!.Value, e.Options!.Count!.Value)));
    }

    [Fact]
    [Parity(Route)]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    public async Task ModifyGuildUserAsync_MovesAndDisconnections_MergeByDestination()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.VoiceChannel("lobby");
        var afk = guild.VoiceChannel("afk");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        lobby.Join(alice);
        lobby.Join(bob);
        using var rest = discord.CreateRestClient();
        Task MoveAsync(ulong userId, ulong channelId) =>
            rest.ModifyGuildUserAsync(guild.Id, userId, o => o.ChannelId = channelId, cancellationToken: Ct);

        await MoveAsync(alice, afk.Id);
        await MoveAsync(bob, afk.Id);
        await MoveAsync(alice, lobby.Id);
        lobby.Leave(alice); // the seed signs nothing
        lobby.Join(alice);
        await DisconnectAsync(rest, guild.Id, alice);
        await DisconnectAsync(rest, guild.Id, bob);

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(
            [
                (AuditLogEvent.GuildUserMove, afk.Id, 2),
                (AuditLogEvent.GuildUserMove, lobby.Id, 1),
                (AuditLogEvent.GuildUserDisconnect, (ulong?)null, 2),
            ],
            entries.Select(e => (e.ActionType, e.Options!.ChannelId, e.Options.Count!.Value))
        );
    }

    [Fact]
    public async Task DeleteMessageAsync_Merged_AllocatesNoId()
    {
        var ids = new DefaultSnowflakeGenerator();
        var allowed = int.MaxValue;
        var generator = new ScriptedGenerator(at => allowed-- > 0 ? ids.Next(at) : throw new InvalidOperationException("No more IDs."));
        await using var discord = FakeDiscord.Create(new() { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var first = general.Message("one", alice);
        var second = general.Message("two", alice);
        using var rest = discord.CreateRestClient();
        await rest.DeleteMessageAsync(general.Id, first, cancellationToken: Ct);

        allowed = 0;
        await rest.DeleteMessageAsync(general.Id, second, cancellationToken: Ct);

        Assert.Equal(2, Assert.Single(await ReadLogAsync(rest, guild.Id)).Options!.Count);
    }
}
