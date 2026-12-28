using System.Net;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary>
/// A guild to judge the permissions and the role hierarchy of a bot without the administrator permission (ADR 0019): three roles,
/// <c>Low</c> under the bot's own role and <c>High</c> above it, <c>@everyone</c> granting only <c>VIEW_CHANNEL</c>.
/// </summary>
internal sealed class Ranks : IAsyncDisposable
{
    private Ranks(FakeDiscord discord, Permissions botPermissions)
    {
        Discord = discord;
        Guild = discord.Seed.Guild("Test", botPermissions: 0);
        Guild.SetRolePermissions(Guild.Id, Permissions.ViewChannel);
        Low = Guild.Role("Low");
        Own = Guild.Role("Bot", options: new() { Permissions = botPermissions });
        High = Guild.Role("High");
        Guild.SetMemberRoles(discord.ApplicationId, [Own]);
        Rest = discord.CreateRestClient();
    }

    public FakeDiscord Discord { get; }

    public RestClient Rest { get; }

    public SeededGuild Guild { get; }

    public ulong Low { get; }

    public ulong Own { get; }

    public ulong High { get; }

    public ulong Bot => Discord.ApplicationId;

    public static Ranks Create(Permissions botPermissions, FakeTimeProvider? clock = null) =>
        new(FakeDiscord.Create(clock is null ? null : new FakeDiscordOptions { TimeProvider = clock }), botPermissions);

    public ulong Member(string name, params ulong[] roles) => Guild.Member(name, options: new() { RoleIds = roles });

    /// <summary>A member under, at or above the bot's rank, the owner of the guild, or the bot itself.</summary>
    public ulong Target(string who) =>
        who switch
        {
            "lower" => Member(who, Low),
            "equal" => Member(who, Own),
            "higher" => Member(who, High),
            "owner" => Guild.OwnerId,
            "bot" => Bot,
            _ => throw new ArgumentOutOfRangeException(nameof(who), who, "Unknown target."),
        };

    public IReadOnlyList<ulong> RolesOf(ulong userId) => [.. Discord.State.FindMember(Guild.Id, userId)!.RoleIds];

    public static async Task AssertRefusedAsync(HttpStatusCode status, int code, Func<Task> call)
    {
        var exception = await Assert.ThrowsAsync<RestException>(call);
        Assert.Equal((status, code), (exception.StatusCode, exception.Error!.Code));
    }

    public static Task Missing(Func<Task> call) => AssertRefusedAsync(HttpStatusCode.Forbidden, 50013, call);

    public async ValueTask DisposeAsync()
    {
        Rest.Dispose();
        await Discord.DisposeAsync();
    }
}
