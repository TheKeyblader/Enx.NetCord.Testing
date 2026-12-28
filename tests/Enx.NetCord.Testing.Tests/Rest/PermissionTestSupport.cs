using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary>The set-up and the refusals of the tests of the permissions of the routes (ADR 0019).</summary>
internal static class PermissionTestSupport
{
    /// <summary>A guild whose bot only has what <c>@everyone</c> grants: no managed role.</summary>
    public static Fixture Plain(Permissions everyone, FakeDiscordOptions? options = null)
    {
        var discord = FakeDiscord.Create(options);
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        guild.SetRolePermissions(guild.Id, everyone);
        return new Fixture(discord, discord.CreateRestClient(), guild, general);
    }

    /// <summary>The bot is refused a permission: 403 <c>50013</c>.</summary>
    public static Task Missing(Func<Task> call) => AssertRefusedAsync(HttpStatusCode.Forbidden, 50013, call);

    /// <summary>The bot has no access: 403 <c>50001</c>.</summary>
    public static Task NoAccess(Func<Task> call) => AssertRefusedAsync(HttpStatusCode.Forbidden, 50001, call);

    public static async Task AssertRefusedAsync(HttpStatusCode status, int code, Func<Task> call)
    {
        var exception = await Assert.ThrowsAsync<RestException>(call);
        Assert.Equal((status, code), (exception.StatusCode, exception.Error!.Code));
    }

    public sealed record Fixture(FakeDiscord Discord, RestClient Rest, SeededGuild Guild, SeededTextChannel General) : IAsyncDisposable
    {
        /// <summary>Replaces what <c>@everyone</c> grants, hence what the bot may do from now on.</summary>
        public void Grant(Permissions everyone) => Guild.SetRolePermissions(Guild.Id, everyone);

        public async ValueTask DisposeAsync()
        {
            Rest.Dispose();
            await Discord.DisposeAsync();
        }
    }
}
